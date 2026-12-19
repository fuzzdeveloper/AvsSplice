// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using AvsSplice.Core;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Controls;

public enum TimelineItemKind { None, Segment, Overlay, Text, Audio }

/// <summary>What is selected on the timeline: a main-track segment, text item or audio clip (index into its list).</summary>
public readonly record struct TimelineSel(TimelineItemKind Kind, int Index)
{
    public static readonly TimelineSel None = new(TimelineItemKind.None, -1);
}

/// <summary>
/// Custom-drawn timeline: ruler, main track, text lanes and audio lanes, playhead.
/// Segments trim/reorder; text and audio items move (also between lanes) and trim; media drops.
/// Each lane group shows its used lanes (at least one). Dragging an item below the last lane
/// creates a new lane, but only if the item's lane keeps other items (one new lane at a time).
/// </summary>
public sealed class TimelineView : FrameworkElement
{
    public const string MediaDragFormat = "AvsSplice.MediaId";

    private const double RulerHeight = 22;
    private const double TrackTop = 30;
    private const double TrackHeight = 58;
    private const double OverlayLaneHeight = 32; // as audio: both show a name + an info line
    private const double TextLaneHeight = 24;
    private const double AudioLaneHeight = 32;
    private const double LaneGap = 2;
    private const double GroupGap = 6;
    private const double EdgeGrab = 6;
    // Beyond the initial viewport, a right-edge trim may add this many timeline seconds per real second.
    private const double MaxTrimGrowthSecondsPerSecond = 30;
    private const double HeaderWidth = 68;
    private const double LeftPad = HeaderWidth + 6;

    private Project? _project;
    private Timeline? _context;   // open group's timeline, or null for the project timeline
    private Func<Project, MediaItem, WaveformData?>? _mediaWaveform;
    private Func<Project, Group, WaveformData?>? _groupWaveform;
    private int _playhead;
    private TimelineSel _sel = TimelineSel.None;
    private bool _multiSelect;
    private readonly HashSet<TimelineSel> _multi = [];
    private Rect? _lasso;
    private Point _lassoStart;
    private bool _lassoDragged;
    private TimelineSel _lassoHit = TimelineSel.None;
    private double _ppf = 1;        // pixels per frame
    private double _scroll;         // first visible frame
    private bool _fitPending = true;  // fit once the control has a width (first layout)
    private int _lastContentEnd;      // content end at the last refresh (to detect growth)

    private enum DragKind { None, Scrub, TrimIn, TrimOut, MovePending, Move, Lasso }
    private DragKind _drag;
    private TimelineSel _dragItem;
    private Point _downPos;
    private int _origStart, _origIn, _origOut, _origLength, _origLoops;
    private bool _editStarted;
    private int _insertMarker = -1;           // main-track insertion index while moving/dropping
    private string[]? _fileDropFiles;         // Explorer files accepted for the main track (null: not ours)
    private (int Lane, int Frame, int Length)? _audioDropMarker;
    private (int Lane, int Frame, int Length)? _overlayDropMarker;
    private int _origSegmentStart, _origSegmentLength;
    private List<int> _snapCandidates = [];
    private int? _snapFrame;           // guide drawn while a drag or media drop is snapped
    private long _trimStartedAt;        // Environment.TickCount64 when the edge drag began
    private long _trimGrowthBase;       // Out/end/length when the edge drag began
    private long _trimVisibleGrowthFrames; // free growth to the initial viewport's right edge (timeline frames)

    public TimelineView()
    {
        Focusable = true;
        // No dotted focus rectangle: the timeline gets focus on every click and after inspector
        // commits, and the adornment would sit over the items permanently.
        FocusVisualStyle = null;
        AllowDrop = true;
        ClipToBounds = true;
        UpdateHeight();
    }

    // ---- Events -----------------------------------------------------------------------

    public event Action<int>? SeekRequested;
    public event Action? SelectionChanged;
    /// <summary>Raised when the playhead frame changes (user navigation, edits or undo).</summary>
    public event Action? PlayheadChanged;
    /// <summary>About to modify the project (take an undo checkpoint). Arg = label.</summary>
    public event Action<string>? EditStarting;
    /// <summary>The project was modified live (during a drag).</summary>
    public event Action? Edited;
    /// <summary>A drag edit finished (regenerate preview).</summary>
    public event Action? EditCompleted;
    public event Action<TimelineSel>? ItemDoubleClicked;
    /// <summary>Media dropped on the main track: (mediaId, insertion index).</summary>
    public event Action<string, int>? MediaDropped;
    /// <summary>Files dragged from Explorer onto the main track: (paths, insertion index).</summary>
    public event Action<string[], int>? FilesDropped;
    /// <summary>Media dropped on an audio lane: (mediaId, lane, timeline frame).</summary>
    public event Action<string, int, int>? AudioDropped;
    /// <summary>Media dropped on an overlay lane: (mediaId, lane, timeline frame).</summary>
    public event Action<string, int, int>? OverlayDropped;
    public event Action? ViewChanged;
    /// <summary>The set of items selected for grouping changed.</summary>
    public event Action? MultiSelectionChanged;

    // ---- Properties ---------------------------------------------------------------------

    public Project? Project
    {
        get => _project;
        set { _project = value; _context = value?.Timeline; _multi.Clear(); _sel = TimelineSel.None; Refresh(); }
    }

    /// <summary>Lookup callbacks supplying cached waveforms for media items and collapsed groups.</summary>
    public void SetWaveformProviders(
        Func<Project, MediaItem, WaveformData?>? mediaWaveform,
        Func<Project, Group, WaveformData?>? groupWaveform)
    {
        _mediaWaveform = mediaWaveform;
        _groupWaveform = groupWaveform;
        InvalidateVisual();
    }

    /// <summary>The timeline being edited: the project's, or an open group's content.</summary>
    public Timeline? Context
    {
        get => _project == null ? null : _context ?? _project.Timeline;
        set
        {
            _context = value;
            _sel = TimelineSel.None;
            _multi.Clear();
            _drag = DragKind.None;
            _lasso = null;
            _lastContentEnd = ContentEnd;
            Refresh();
            MultiSelectionChanged?.Invoke();
        }
    }

    /// <summary>Multi-select mode is only for feeding Group; dragging trims/moves is disabled.</summary>
    public bool MultiSelectMode
    {
        get => _multiSelect;
        set
        {
            if (_multiSelect == value) return;
            _multiSelect = value;
            if (!value) _multi.Clear();
            _drag = DragKind.None;
            _lasso = null;
            ReleaseMouseCapture();
            InvalidateVisual();
            UpdateAutomation();
            MultiSelectionChanged?.Invoke();
        }
    }

    public IReadOnlyCollection<TimelineSel> MultiSelection => _multi;

    public void ClearMultiSelection()
    {
        if (_multi.Count == 0) return;
        _multi.Clear();
        InvalidateVisual();
        MultiSelectionChanged?.Invoke();
    }

    /// <summary>Pixels per frame (saved/restored when opening and closing a group).</summary>
    public double PixelsPerFrame
    {
        get => _ppf;
        set { _ppf = Math.Clamp(value, 0.0005, 40); _fitPending = false; InvalidateVisual(); }
    }

    private bool _showOverlays = true;
    /// <summary>UI visibility only: hidden overlays remain in the project and its output extent.</summary>
    public bool ShowOverlays
    {
        get => _showOverlays;
        set
        {
            if (_showOverlays == value) return;
            ReleaseMouseCapture();
            _showOverlays = value;
            _overlayDropMarker = null;
            if (!value && _sel.Kind == TimelineItemKind.Overlay) SetSelected(TimelineSel.None);
            Refresh();
        }
    }

    private bool _showCustomCodeIndicators = true;
    /// <summary>UI visibility only: code still generates when its timeline indicator is hidden.</summary>
    public bool ShowCustomCodeIndicators
    {
        get => _showCustomCodeIndicators;
        set
        {
            if (_showCustomCodeIndicators == value) return;
            _showCustomCodeIndicators = value;
            InvalidateVisual();
        }
    }

    public int Playhead
    {
        get => _playhead;
        set
        {
            if (_playhead == value) return;
            _playhead = value;
            EnsureVisible(value);
            InvalidateVisual();
            UpdateAutomation();
            PlayheadChanged?.Invoke();
        }
    }

    public TimelineSel Selection
    {
        get => _sel;
        set
        {
            var v = Validate(value);
            if (_sel == v) return;
            _sel = v;
            InvalidateVisual();
            UpdateAutomation();
        }
    }

    /// <summary>Selected main-track segment index, or -1. Setting it selects a segment.</summary>
    public int SelectedIndex
    {
        get => _sel.Kind == TimelineItemKind.Segment ? _sel.Index : -1;
        set => Selection = new TimelineSel(TimelineItemKind.Segment, value);
    }

    private TimelineSel Validate(TimelineSel s)
    {
        if (_project == null || s.Index < 0 || (!ShowOverlays && s.Kind == TimelineItemKind.Overlay)) return TimelineSel.None;
        var tl = Context!;
        int count = s.Kind switch
        {
            TimelineItemKind.Segment => tl.Main.Count,
            TimelineItemKind.Overlay => tl.Overlays.Count,
            TimelineItemKind.Text => tl.Texts.Count,
            TimelineItemKind.Audio => tl.Audio.Count,
            _ => 0,
        };
        return s.Index < count ? s : TimelineSel.None;
    }

    /// <summary>Length of the output: the main track, or the text/audio extent when the main track is empty.</summary>
    public int Length => _project == null ? 0
        : Context!.Main.Count > 0 ? Context!.LayoutMain().Length : ContentEnd;

    /// <summary>
    /// Last frame (inclusive) that an overlay, text item or audio clip may reach: the end of the
    /// main track. Without a main track there is no limit – the items themselves define the length.
    /// Dragging is limited to this (the inspector isn't); the video lane itself is never limited.
    /// </summary>
    private int MaxItemEnd => _project != null && Context!.Main.Count > 0
        ? Context!.LayoutMain().Length - 1
        : int.MaxValue;

    /// <summary>Last frame (exclusive) used by anything on the timeline.</summary>
    private int ContentEnd
    {
        get
        {
            if (_project == null) return 0;
            var tl = Context!;
            return new[] { tl.LayoutMain().Length }
                .Concat(tl.Overlays.Select(o => o.End + 1))
                .Concat(tl.Texts.Select(t => t.End + 1))
                .Concat(tl.Audio.Select(a => a.End + 1)).Max();
        }
    }

    /// <summary>
    /// Total scrollable extent in frames: the timeline plus some slack to scroll past the end,
    /// but just the view when everything already fits from the left (no pointless scrollbar).
    /// </summary>
    public double ExtentFrames
    {
        get
        {
            int end = ContentEnd;
            double visible = VisibleFrames;
            return _scroll <= 0 && end <= visible ? visible : Math.Max(end * 1.05 + 30, visible);
        }
    }
    public double VisibleFrames => Math.Max(1, (ActualWidth - LeftPad) / _ppf);
    public double ScrollFrames
    {
        get => _scroll;
        set
        {
            _scroll = Math.Clamp(value, 0, Math.Max(0, ExtentFrames - VisibleFrames));
            InvalidateVisual();
            ViewChanged?.Invoke();
        }
    }

    /// <summary>
    /// Call after the project changed. The scale is only changed here when the content grew
    /// past the right edge of the view while it used to fit (adding media, dragging an edge
    /// out): then the view zooms out to show everything. Shrinking never rescales – fitting is
    /// otherwise only done by <see cref="FitAll"/> (the "Zoom to fit" button, opening a project).
    /// </summary>
    public void Refresh()
    {
        _sel = Validate(_sel);
        if (_multi.Count > 0) _multi.RemoveWhere(s => Validate(s).Kind == TimelineItemKind.None);
        UpdateHeight();
        int end = ContentEnd;
        if (ActualWidth > 0 && !_fitPending)
        {
            double viewEnd = _scroll + VisibleFrames;
            if (end > _lastContentEnd && _lastContentEnd <= viewEnd && end > viewEnd) FitAll(raise: false);
        }
        _lastContentEnd = end;
        InvalidateVisual();
        UpdateAutomation();
        ViewChanged?.Invoke();
    }

    // ---- Automation (accessibility and UI tests) ----------------------------------------

    protected override AutomationPeer OnCreateAutomationPeer() => new TimelineAutomationPeer(this);

    /// <summary>
    /// Publishes a readable description of the timeline: the Name is a one-line summary and the
    /// HelpText dumps the view, the selection and every item with its frames. The control paints
    /// itself, so this is the only way automation (or a screen reader) can see what is in it.
    /// </summary>
    private void UpdateAutomation()
    {
        AutomationProperties.SetAutomationId(this, "Timeline");
        if (Context is not { } tl || _project is null)
        {
            AutomationProperties.SetName(this, "Timeline (empty)");
            AutomationProperties.SetHelpText(this, "");
            return;
        }

        var (_, total) = tl.LayoutMain();
        bool inGroup = _context is not null && !ReferenceEquals(_context, _project.Timeline);
        string context = inGroup
            ? $"group \"{_project.GroupLabel(_project.Groups.FirstOrDefault(g => ReferenceEquals(g.Content, _context)))}\""
            : "project";
        AutomationProperties.SetName(this,
            $"Timeline: {context}, {tl.Main.Count} segment(s), {total} frames");

        var sb = new StringBuilder();
        sb.AppendLine($"context: {context}");
        sb.AppendLine($"selection: {Describe(_sel)}");
        if (_multiSelect) sb.AppendLine($"multi-select: on, {_multi.Count} item(s) waiting for Group");
        sb.AppendLine($"view: {_ppf:0.####} px/frame, scroll {_scroll:0.##}, playhead {_playhead}");
        sb.AppendLine($"counts: {tl.Main.Count} segment(s), {tl.Overlays.Count} overlay(s), " +
                      $"{tl.Texts.Count} text(s), {tl.Audio.Count} audio clip(s)");
        for (int i = 0; i < tl.Main.Count; i++) sb.AppendLine("  " + Describe(new TimelineSel(TimelineItemKind.Segment, i)));
        for (int i = 0; i < tl.Overlays.Count; i++) sb.AppendLine("  " + Describe(new TimelineSel(TimelineItemKind.Overlay, i)));
        for (int i = 0; i < tl.Texts.Count; i++) sb.AppendLine("  " + Describe(new TimelineSel(TimelineItemKind.Text, i)));
        for (int i = 0; i < tl.Audio.Count; i++) sb.AppendLine("  " + Describe(new TimelineSel(TimelineItemKind.Audio, i)));
        AutomationProperties.SetHelpText(this, sb.ToString().TrimEnd());
    }

    // ---- Item automation surface (used by TimelineAutomationPeer) --------------------------

    internal IReadOnlyList<TimelineSel> AutomationItems()
    {
        var list = new List<TimelineSel>();
        if (Context is not { } tl) return list;
        for (int i = 0; i < tl.Main.Count; i++) list.Add(new TimelineSel(TimelineItemKind.Segment, i));
        for (int i = 0; i < tl.Overlays.Count; i++) list.Add(new TimelineSel(TimelineItemKind.Overlay, i));
        for (int i = 0; i < tl.Texts.Count; i++) list.Add(new TimelineSel(TimelineItemKind.Text, i));
        for (int i = 0; i < tl.Audio.Count; i++) list.Add(new TimelineSel(TimelineItemKind.Audio, i));
        return list;
    }

    internal string AutomationItemName(TimelineSel s) => Describe(s);

    internal Rect AutomationItemBounds(TimelineSel s) => Context is null ? Rect.Empty : ItemRect(Validate(s));

    internal bool AutomationIsSelected(TimelineSel s) => s == _sel || _multi.Contains(s);

    /// <summary>Select an item (UIA Select/Invoke) or add it to the multi-select set.</summary>
    internal void AutomationSelect(TimelineSel s, bool add)
    {
        s = Validate(s);
        if (s.Kind == TimelineItemKind.None) return;
        if (add && _multiSelect)
        {
            _multi.Add(s);
        }
        else
        {
            _multi.Clear();
            _sel = s;
        }
        InvalidateVisual();
        UpdateAutomation();
        SelectionChanged?.Invoke();
        MultiSelectionChanged?.Invoke();
    }

    internal void AutomationSetSelection(IReadOnlyList<TimelineSel> items, bool additive, bool clear)
    {
        var oldSel = _sel;
        var oldMulti = _multi.ToList();
        bool oldMultiMode = _multiSelect;
        var target = new List<TimelineSel>();
        if (additive && !clear)
        {
            if (_sel.Kind != TimelineItemKind.None) target.Add(_sel);
            target.AddRange(_multi);
        }
        foreach (var item in items)
        {
            var v = Validate(item);
            if (v.Kind == TimelineItemKind.None) continue;
            if (!target.Contains(v)) target.Add(v);
        }
        _multi.Clear();
        if (target.Count == 0)
        {
            _sel = TimelineSel.None;
            _multiSelect = false;
        }
        else if (target.Count == 1)
        {
            _sel = target[0];
            _multiSelect = false;
        }
        else
        {
            _sel = TimelineSel.None;
            foreach (var item in target) _multi.Add(item);
            _multiSelect = true;
        }
        bool changed = _sel != oldSel || _multiSelect != oldMultiMode || !_multi.SequenceEqual(oldMulti);
        if (!changed) return;
        InvalidateVisual();
        UpdateAutomation();
        SelectionChanged?.Invoke();
        MultiSelectionChanged?.Invoke();
    }

    internal void RestoreSelection(TimelineSel selection, IEnumerable<TimelineSel> multi, bool multiMode)
    {
        _multi.Clear();
        _sel = Validate(selection);
        foreach (var item in multi)
        {
            var v = Validate(item);
            if (v.Kind != TimelineItemKind.None) _multi.Add(v);
        }
        _multiSelect = multiMode && _multi.Count > 0;
        InvalidateVisual();
        UpdateAutomation();
    }

    internal void AutomationDeselect(TimelineSel s)
    {
        if (_multi.Remove(s))
        {
            InvalidateVisual();
            UpdateAutomation();
            MultiSelectionChanged?.Invoke();
        }
        else if (_sel == s)
        {
            _sel = TimelineSel.None;
            InvalidateVisual();
            UpdateAutomation();
            SelectionChanged?.Invoke();
        }
    }

    /// <summary>One line for an item: kind, index, name, project frames, length, odd properties.</summary>
    private string Describe(TimelineSel s)
    {
        if (Context is not { } tl || _project is null) return "none";
        switch (s.Kind)
        {
            case TimelineItemKind.Segment when (uint)s.Index < tl.Main.Count:
            {
                var seg = tl.Main[s.Index];
                var (starts, _) = tl.LayoutMain();
                string name = seg.IsGroup && _project.FindGroup(seg.GroupId) == null
                    ? "(missing group)"
                    : _project.ClipName(seg);
                var extra = new List<string>();
                if (seg.IsGroup) extra.Add("group");
                if (seg.In > 0 || seg.Out > 0) extra.Add($"source {seg.In}–{seg.Out}");
                if (Math.Abs(seg.Speed - 1) > 1e-9) extra.Add($"speed {seg.Speed:0.###}");
                if (seg.Loops != 1) extra.Add($"loops {seg.Loops}");
                if (seg.TransitionOut is { Kind: not TransitionKind.Cut } t) extra.Add($"transition {TransitionName(t.Kind)} {t.Frames}f");
                int start = starts[s.Index];
                return $"segment {s.Index} \"{name}\" {start}–{start + seg.Length - 1} ({seg.Length})"
                    + (extra.Count > 0 ? " [" + string.Join(", ", extra) + "]" : "");
            }
            case TimelineItemKind.Overlay when (uint)s.Index < tl.Overlays.Count:
            {
                var o = tl.Overlays[s.Index];
                string name = o.Kind == OverlayKind.Media
                    ? _project.FindMedia(o.MediaId)?.FileName ?? "(missing media)"
                    : o.Kind.ToString().ToLowerInvariant();
                return $"overlay {s.Index} \"{name}\" lane {o.Lane} {o.Start}–{o.Start + o.Length - 1} ({o.Length})";
            }
            case TimelineItemKind.Text when (uint)s.Index < tl.Texts.Count:
            {
                var t = tl.Texts[s.Index];
                string text = t.Text.Replace("\r", "").Replace("\n", " ⏎ ");
                if (text.Length > 40) text = text[..40] + "…";
                return $"text {s.Index} \"{text}\" lane {t.Lane} {t.Start}–{t.Start + t.Length - 1} ({t.Length})";
            }
            case TimelineItemKind.Audio when (uint)s.Index < tl.Audio.Count:
            {
                var a = tl.Audio[s.Index];
                string name = a.Label is { Length: > 0 } label ? label
                    : _project.FindMedia(a.MediaId)?.FileName ?? "(missing media)";
                return $"audio {s.Index} \"{name}\" lane {a.Lane} {a.Start}–{a.End} ({a.Length})";
            }
            default: return "none";
        }
    }

    /// <summary>Zooms so that everything on the timeline is visible.</summary>
    public void FitAll(bool raise = true)
    {
        // Before the first layout there is no width to fit into: fit once it is known.
        _fitPending = ActualWidth <= 0;
        double frames = Math.Max(ContentEnd, 30 * 10);
        _ppf = Math.Max(0.0005, (Math.Max(100, ActualWidth) - LeftPad - 20) / frames);
        _scroll = 0;
        _lastContentEnd = ContentEnd;
        InvalidateVisual();
        if (raise) ViewChanged?.Invoke();
    }

    public void Zoom(double factor, double aroundX)
    {
        double f = FrameAt(aroundX);
        _ppf = Math.Clamp(_ppf * factor, 0.0005, 40);
        ScrollFrames = f - (aroundX - LeftPad) / _ppf; // clamps, raises
    }

    private void EnsureVisible(int frame)
    {
        if (ActualWidth <= 0) return;
        if (frame < _scroll || frame > _scroll + VisibleFrames * 0.98)
            ScrollFrames = Math.Max(0, frame - VisibleFrames * 0.1);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_fitPending) FitAll();
        else ViewChanged?.Invoke();
    }

    // ---- Geometry -----------------------------------------------------------------------------

    private double XOf(double frame) => LeftPad + (frame - _scroll) * _ppf;
    private double FrameAt(double x) => _scroll + (x - LeftPad) / _ppf;
    private int FrameAtClamped(double x) => Math.Clamp((int)Math.Floor(FrameAt(x)), 0, Math.Max(0, Length - 1));

    private Rational Fps => _project?.Settings.Fps is { IsValid: true } f ? f : Rational.Fps30;

    /// <summary>Lanes shown per group: used lanes, at least one.</summary>
    private int OverlayLanes => ShowOverlays ? (Context?.Overlays.Select(o => o.Lane).DefaultIfEmpty(0).Max() ?? 0) + 1 : 0;
    private int TextLanes => (Context?.Texts.Select(t => t.Lane).DefaultIfEmpty(0).Max() ?? 0) + 1;
    private int AudioLanes => (Context?.Audio.Select(a => a.Lane).DefaultIfEmpty(0).Max() ?? 0) + 1;

    /// <summary>Overlays sit just below the video track (above it in the picture, below the text).</summary>
    private static double OverlayTop(int lane) => TrackTop + TrackHeight + GroupGap + lane * (OverlayLaneHeight + LaneGap);
    private double TextTop(int lane) => OverlayTop(OverlayLanes) + (ShowOverlays ? GroupGap : 0) + lane * (TextLaneHeight + LaneGap);
    private double AudioTop(int lane) => TextTop(TextLanes) + GroupGap + lane * (AudioLaneHeight + LaneGap);

    private void UpdateHeight() => Height = AudioTop(AudioLanes) + 6;

    /// <summary>Which row is at y: the main track, a text lane or an audio lane.</summary>
    private (TimelineItemKind Group, int Lane) RowAt(double y)
    {
        if (y >= TrackTop && y < TrackTop + TrackHeight) return (TimelineItemKind.Segment, 0);
        for (int i = 0; i < OverlayLanes; i++)
            if (y >= OverlayTop(i) && y < OverlayTop(i) + OverlayLaneHeight + LaneGap) return (TimelineItemKind.Overlay, i);
        for (int i = 0; i < TextLanes; i++)
            if (y >= TextTop(i) && y < TextTop(i) + TextLaneHeight + LaneGap) return (TimelineItemKind.Text, i);
        for (int i = 0; i < AudioLanes; i++)
            if (y >= AudioTop(i) && y < AudioTop(i) + AudioLaneHeight + LaneGap) return (TimelineItemKind.Audio, i);
        return (TimelineItemKind.None, -1);
    }

    private Rect ItemRect(TimelineSel s)
    {
        var tl = Context!;
        switch (s.Kind)
        {
            case TimelineItemKind.Segment:
            {
                int start = tl.LayoutMain().Starts[s.Index];
                return SpanRect(start, tl.Main[s.Index].Length, TrackTop, TrackHeight);
            }
            case TimelineItemKind.Overlay:
            {
                var o = tl.Overlays[s.Index];
                return SpanRect(o.Start, o.Length, OverlayTop(o.Lane), OverlayLaneHeight);
            }
            case TimelineItemKind.Text:
            {
                var t = tl.Texts[s.Index];
                return SpanRect(t.Start, t.Length, TextTop(t.Lane), TextLaneHeight);
            }
            case TimelineItemKind.Audio:
            {
                var a = tl.Audio[s.Index];
                return SpanRect(a.Start, a.Length, AudioTop(a.Lane), AudioLaneHeight);
            }
            default: return Rect.Empty;
        }
    }

    private Rect SpanRect(int start, int length, double top, double height)
    {
        double x0 = XOf(start), x1 = XOf(start + length);
        return new Rect(x0, top, Math.Max(1, x1 - x0), height);
    }

    /// <summary>Insertion index (0..Count) for a drop at x, based on segment midpoints.</summary>
    private int InsertionIndexAt(double x)
    {
        if (_project == null) return 0;
        var (starts, _) = Context!.LayoutMain();
        var main = Context!.Main;
        double f = FrameAt(x);
        for (int i = 0; i < main.Count; i++)
            if (f < starts[i] + main[i].Length / 2.0) return i;
        return main.Count;
    }

    private double InsertionX(int index)
    {
        if (_project == null) return LeftPad;
        var (starts, length) = Context!.LayoutMain();
        return XOf(index < starts.Length ? starts[index] : length);
    }

    // ---- Rendering ------------------------------------------------------------------------------

    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Brush Bg = Frozen(new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1C)));
    private static readonly Brush LaneBg = Frozen(new SolidColorBrush(Color.FromRgb(0x23, 0x23, 0x25)));
    private static readonly Brush HeaderBg = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2D)));
    private static readonly Brush RulerBg = HeaderBg;
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)));
    private static readonly Brush DimBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x88, 0x88, 0x88)));
    private static readonly Brush TextItemBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0x74, 0x2C)));
    private static readonly Brush OverlayItemBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x8C, 0x3A, 0x5A)));
    private static readonly Brush BoxItemBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x5D, 0x45, 0x60)));
    private static readonly Brush BlurItemBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4A, 0x55, 0x6E)));
    private static readonly Brush AudioItemBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x7D, 0x5A)));
    /// <summary>Empty (generated colour) clips show their hex in the label, not on the bar.</summary>
    private static readonly Brush BlankClipBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3F)));
    /// <summary>Group clips (a whole scene on one clip).</summary>
    private static readonly Brush GroupBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2E, 0x5E, 0x63)));
    /// <summary>Timeline label glyphs; edit these to try another character.</summary>
    private const char GroupIndicator = '▣';
    private const char CustomCodeIndicator = 'ƒ';
    private const char AnimationIndicator = '◆';
    private static readonly Brush LassoBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)));
    private static readonly Pen LassoPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xE0, 0x70)), 1));
    private static readonly Pen TickPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77)), 1));
    private static readonly Pen PlayheadPen = Frozen(new Pen(Brushes.Red, 1.5));
    private static readonly Pen SelectPen = Frozen(new Pen(Brushes.White, 2));
    private static readonly Pen SegPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 1));
    private static readonly Pen InsertPen = Frozen(new Pen(Brushes.Gold, 3));
    private static readonly Pen DropPen = Frozen(new Pen(Brushes.Gold, 2));
    private static readonly Pen SnapPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x4F, 0xC3, 0xF7)), 1.5));
    private static readonly Brush DissolveBrush = Frozen(new LinearGradientBrush(
        Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF), 0));
    /// <summary>Dark bottom-anchored audio waveform silhouette drawn behind fades and labels.</summary>
    private static readonly Brush WaveformBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x98, 0x0A, 0x10, 0x14)));

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.DrawRectangle(Bg, null, new Rect(0, 0, w, h));
        dc.DrawRectangle(RulerBg, null, new Rect(0, 0, w, RulerHeight));
        for (int i = 0; i < OverlayLanes; i++) dc.DrawRectangle(LaneBg, null, new Rect(0, OverlayTop(i), w, OverlayLaneHeight));
        for (int i = 0; i < TextLanes; i++) dc.DrawRectangle(LaneBg, null, new Rect(0, TextTop(i), w, TextLaneHeight));
        for (int i = 0; i < AudioLanes; i++) dc.DrawRectangle(LaneBg, null, new Rect(0, AudioTop(i), w, AudioLaneHeight));

        DrawRuler(dc, dpi);

        if (_project != null)
        {
            if (Context!.Main.Count == 0)
            {
                var ft = Text("Drag media here, or select media and press “Add to timeline”.", 12, dpi, TextBrush);
                dc.DrawText(ft, new Point(LeftPad + 6, TrackTop + TrackHeight / 2 - ft.Height / 2));
            }
            else DrawMainTrack(dc, w, dpi);
            if (ShowOverlays) DrawOverlays(dc, w, dpi);
            DrawTexts(dc, w, dpi);
            DrawAudio(dc, w, dpi);

            if (_sel.Kind != TimelineItemKind.None)
            {
                var r = ItemRect(_sel);
                dc.DrawRectangle(null, SelectPen, new Rect(r.X + 1, r.Y + 1, Math.Max(1, r.Width - 2), r.Height - 2));
            }
            foreach (var item in _multi)
            {
                if (item == _sel) continue;
                var r = ItemRect(item);
                dc.DrawRectangle(null, SelectPen, new Rect(r.X + 1, r.Y + 1, Math.Max(1, r.Width - 2), r.Height - 2));
            }
            if (_lasso is { } lasso)
                dc.DrawRectangle(LassoBrush, LassoPen, lasso);
        }

        if (_insertMarker >= 0)
        {
            double x = InsertionX(_insertMarker);
            dc.DrawLine(InsertPen, new Point(x, TrackTop - 4), new Point(x, TrackTop + TrackHeight + 4));
        }
        if (_audioDropMarker is { } dm)
            dc.DrawRectangle(null, DropPen, SpanRect(dm.Frame, dm.Length, AudioTop(dm.Lane), AudioLaneHeight));
        if (_overlayDropMarker is { } om)
            dc.DrawRectangle(null, DropPen, SpanRect(om.Frame, om.Length, OverlayTop(om.Lane), OverlayLaneHeight));
        if (_snapFrame is int snapFrame)
        {
            double sx = XOf(snapFrame);
            if (sx >= LeftPad && sx <= w)
                dc.DrawLine(SnapPen, new Point(sx, RulerHeight), new Point(sx, h));
        }

        DrawHeaders(dc, h, dpi);

        // Playhead.
        double px = XOf(_playhead);
        if (px >= LeftPad - 1 && px <= w)
        {
            dc.DrawLine(PlayheadPen, new Point(px, 0), new Point(px, h));
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(px - 6, 0), true, true);
                g.LineTo(new Point(px + 6, 0), false, false);
                g.LineTo(new Point(px, 9), false, false);
            }
            dc.DrawGeometry(Brushes.Red, null, tri);
        }
    }

    /// <summary>Row names in a gutter left of frame 0 (drawn over anything scrolled under it).</summary>
    private void DrawHeaders(DrawingContext dc, double h, double dpi)
    {
        dc.DrawRectangle(HeaderBg, null, new Rect(0, RulerHeight, HeaderWidth, h - RulerHeight));
        dc.DrawRectangle(RulerBg, null, new Rect(0, 0, LeftPad, RulerHeight));
        void Label(string s, double top, double height)
        {
            var ft = Text(s, 11, dpi, TextBrush);
            dc.DrawText(ft, new Point(6, top + (height - ft.Height) / 2));
        }
        Label("Video", TrackTop, TrackHeight);
        for (int i = 0; i < OverlayLanes; i++) Label($"Overlay {i + 1}", OverlayTop(i), OverlayLaneHeight);
        for (int i = 0; i < TextLanes; i++) Label($"Text {i + 1}", TextTop(i), TextLaneHeight);
        for (int i = 0; i < AudioLanes; i++) Label($"Audio {i + 1}", AudioTop(i), AudioLaneHeight);
    }

    private void DrawMainTrack(DrawingContext dc, double w, double dpi)
    {
        var main = Context!.Main;
        var (starts, length) = Context!.LayoutMain();

        // Pass 1: clip fills + audio waveforms. Pass 2: transitions and global fades. Pass 3: labels.
        // Waveforms sit directly on top of the clip background so fade wedges, dissolve markers and
        // text labels all render cleanly over them.
        for (int i = 0; i < main.Count; i++)
        {
            var seg = main[i];
            var rect = SpanRect(starts[i], seg.Length, TrackTop, TrackHeight);
            if (rect.Right < 0 || rect.X > w) continue;
            var media = seg.IsGroup ? null : _project!.FindMedia(seg.MediaId);
            dc.DrawRectangle(seg.IsGroup ? GroupBrushFor(seg)
                : seg.IsBlank ? BlankClipBrush : SegmentBrush(seg.MediaId, media?.Kind), SegPen, rect);

            WaveformData? wave = seg.IsGroup
                ? (_project!.FindGroup(seg.GroupId) is { } g ? _groupWaveform?.Invoke(_project, g) : null)
                : (!seg.IsBlank && media != null ? _mediaWaveform?.Invoke(_project!, media) : null);
            if (wave != null)
                DrawSegmentWaveform(dc, rect, starts[i], seg, wave, w);
        }

        // Transitions on top of the segments.
        for (int i = 0; i < main.Count - 1; i++)
        {
            var t = main[i].TransitionOut;
            if (t == null || t.Kind == TransitionKind.Cut || t.Frames <= 0) continue;
            double end = XOf(starts[i] + main[i].Length);
            if (t.Kind == TransitionKind.Dissolve)
            {
                double x0 = XOf(starts[i + 1]);
                var r = new Rect(x0, TrackTop + TrackHeight - 16, Math.Max(2, end - x0), 16);
                dc.DrawRectangle(DissolveBrush, null, r);
                if (r.Width > 14) dc.DrawText(Text("✕", 11, dpi, Brushes.Black), new Point(r.X + r.Width / 2 - 4, r.Y + 1));
            }
            else
            {
                double fw = Math.Max(3, t.Frames * _ppf);
                var c = RgbColor(t.Color);
                if (t.Kind != TransitionKind.CutFadeIn)
                    DrawFadeWedge(dc, end, fw, toRight: false, c, TrackTop, TrackHeight);
                if (t.Kind != TransitionKind.FadeOutCut)
                    DrawFadeWedge(dc, end, fw, toRight: true, c, TrackTop, TrackHeight);
            }
        }

        // Global fades.
        var tl = Context!;
        if (tl.FadeInFrames > 0)
            DrawFadeWedge(dc, XOf(0), Math.Max(3, tl.FadeInFrames * _ppf), toRight: true, RgbColor(tl.FadeInColor), TrackTop, TrackHeight);
        if (tl.FadeOutFrames > 0)
            DrawFadeWedge(dc, XOf(length), Math.Max(3, tl.FadeOutFrames * _ppf), toRight: false, RgbColor(tl.FadeOutColor), TrackTop, TrackHeight);

        // Pass 3: labels, on top of the fade wedges so fades never hide them.
        for (int i = 0; i < main.Count; i++)
        {
            var seg = main[i];
            var rect = SpanRect(starts[i], seg.Length, TrackTop, TrackHeight);
            if (rect.Right < 0 || rect.X > w || rect.Width <= 24) continue;
            var media = seg.IsGroup ? null : _project!.FindMedia(seg.MediaId);
            var group = seg.IsGroup ? _project!.FindGroup(seg.GroupId) : null;
            dc.PushClip(new RectangleGeometry(new Rect(rect.X + 3, rect.Y, rect.Width - 6, rect.Height)));
            string name = seg.IsGroup && group == null ? "(missing group)" : _project!.ClipName(seg);
            if (ShowCustomCodeIndicators && !string.IsNullOrWhiteSpace(seg.CustomCode)) name = CustomCodeIndicator + " " + name;
            if (seg.IsGroup) name = GroupIndicator + " " + name;
            dc.DrawText(Text(name, 12, dpi, Brushes.White, bold: true), new Point(rect.X + 5, rect.Y + 4));
            string range = seg.IsGroup
                ? $"{group?.Content.Main.Count ?? 0} clips · {group?.Content.Overlays.Count ?? 0} ov · {group?.Content.Texts.Count ?? 0} text · {group?.Content.Audio.Count ?? 0} audio  ({FormatDuration(seg.Length)})"
                : seg.IsBlank ? $"#{seg.BlankColor:X6}  ({FormatDuration(seg.Length)})"
                : $"{seg.In}–{seg.Out}  ({FormatDuration(seg.Length)})";
            dc.DrawText(Text(range, 11, dpi, TextBrush), new Point(rect.X + 5, rect.Y + 22));
            var extra = new List<string>();
            if (seg.IsGroup)
            {
                int contentLen = group?.Content.LayoutMain().Length ?? 0;
                if (contentLen > 0) extra.Add($"content {contentLen}f");
                if (seg.In > 0 || seg.Out != contentLen - 1) extra.Add($"trim {seg.In}–{seg.Out}");
            }
            if (seg.Fit is { } fit) extra.Add(fit.ToString().ToLowerInvariant());
            if (seg.HasSpeed) extra.Add(FormatNum(seg.Speed) + "×");
            if (seg.Loops > 1) extra.Add(seg.SourceLength == 1 ? $"freeze ×{seg.Loops}" : $"loop ×{seg.Loops}");
            if (seg.Crop is { IsEmpty: false }) extra.Add("crop");
            if (Math.Abs(seg.Volume - 1) > 1e-9) extra.Add("vol " + FormatNum(seg.Volume));
            if (extra.Count > 0) dc.DrawText(Text(string.Join("  ", extra), 10, dpi, TextBrush), new Point(rect.X + 5, rect.Y + 39));
            dc.Pop();
        }
    }

    private void DrawOverlays(DrawingContext dc, double w, double dpi)
    {
        var overlays = Context!.Overlays;
        for (int i = 0; i < overlays.Count; i++)
        {
            var o = overlays[i];
            var r = SpanRect(o.Start, o.Length, OverlayTop(o.Lane), OverlayLaneHeight);
            if (r.Right < 0 || r.X > w) continue;
            dc.DrawRectangle(o.Kind switch { OverlayKind.Box => BoxItemBrush, OverlayKind.Blur => BlurItemBrush, _ => OverlayItemBrush }, SegPen, r);
            DrawItemFades(dc, r, o.FadeIn, o.FadeOut);
            if (r.Width > 16)
            {
                dc.PushClip(new RectangleGeometry(new Rect(r.X + 2, r.Y, r.Width - 4, r.Height)));
                string name = o.Label is { Length: > 0 } l ? l
                    : o.Kind == OverlayKind.Box ? $"box {o.Width ?? 0}×{o.Height ?? 0}"
                    : o.Kind == OverlayKind.Blur ? $"blur {o.Width ?? 0}×{o.Height ?? 0}"
                    : _project!.FindMedia(o.MediaId)?.FileName ?? "(missing media)";
                // Right of the custom-code mark: "ƒ ◆ name".
                if (ShowCustomCodeIndicators && o.IsAnimated) name = AnimationIndicator + " " + name;
                if (ShowCustomCodeIndicators && !string.IsNullOrWhiteSpace(o.CustomCode)) name = CustomCodeIndicator + " " + name;
                dc.DrawText(Text(name, 11, dpi, Brushes.White, bold: true), new Point(r.X + 4, r.Y + 1));
                // Second line like the main track's: source range (when there is one) and
                // duration, then the settings that differ from the defaults.
                var info = new List<string>();
                if (Edits.OverlayHasSource(_project!, o)) info.Add($"{o.In}–{o.Out}");
                info.Add($"({FormatDuration(o.Length)})");
                if (o.Opacity < 1) info.Add("op " + FormatNum(o.Opacity));
                if (o.Kind == OverlayKind.Blur) info.Add("strength " + o.BlurStrength);
                else
                {
                    // Mask and blend mode are not used by blurs.
                    if (o.Mask != OverlayMask.None) info.Add(o.Mask.ToString().ToLowerInvariant());
                    if (o.Mode != OverlayMode.Blend) info.Add(o.Mode.ToString().ToLowerInvariant());
                }
                dc.DrawText(Text(string.Join("  ", info), 11, dpi, TextBrush), new Point(r.X + 4, r.Y + 16));
                dc.Pop();
            }
        }
    }

    private void DrawTexts(DrawingContext dc, double w, double dpi)
    {
        var texts = Context!.Texts;
        for (int i = 0; i < texts.Count; i++)
        {
            var t = texts[i];
            var r = SpanRect(t.Start, t.Length, TextTop(t.Lane), TextLaneHeight);
            if (r.Right < 0 || r.X > w) continue;
            dc.DrawRectangle(TextItemBrush, SegPen, r);
            DrawItemFades(dc, r, t.FadeIn, t.FadeOut);
            if (r.Width > 16)
            {
                dc.PushClip(new RectangleGeometry(new Rect(r.X + 2, r.Y, r.Width - 4, r.Height)));
                string first = t.Text.Replace("\r", "").Split('\n')[0];
                if (ShowCustomCodeIndicators && t.IsAnimated) first = AnimationIndicator + " " + first;
                if (ShowCustomCodeIndicators && !string.IsNullOrWhiteSpace(t.CustomCode))
                    first = CustomCodeIndicator + " " + (first.Length > 0 ? first : "(empty)");
                dc.DrawText(Text(first.Length > 0 ? first : "(empty)", 11, dpi, Brushes.White), new Point(r.X + 4, r.Y + 4));
                dc.Pop();
            }
        }
    }

    private void DrawAudio(DrawingContext dc, double w, double dpi)
    {
        var clips = Context!.Audio;
        for (int i = 0; i < clips.Count; i++)
        {
            var a = clips[i];
            var r = SpanRect(a.Start, a.Length, AudioTop(a.Lane), AudioLaneHeight);
            if (r.Right < 0 || r.X > w) continue;
            dc.DrawRectangle(AudioItemBrush, SegPen, r);
            if (_project!.FindMedia(a.MediaId) is { } media && _mediaWaveform?.Invoke(_project, media) is { } wave)
                DrawAudioClipWaveform(dc, r, a, wave, w);
            DrawItemFades(dc, r, a.FadeIn, a.FadeOut);
            if (r.Width > 16)
            {
                dc.PushClip(new RectangleGeometry(new Rect(r.X + 2, r.Y, r.Width - 4, r.Height)));
                string name = a.Label is { Length: > 0 } l ? l : _project!.FindMedia(a.MediaId)?.FileName ?? "(missing media)";
                if (ShowCustomCodeIndicators && !string.IsNullOrWhiteSpace(a.CustomCode)) name = CustomCodeIndicator + " " + name;
                dc.DrawText(Text(name, 11, dpi, Brushes.White, bold: true), new Point(r.X + 4, r.Y + 1));
                var info = new List<string> { $"{a.In}–{a.Out}", $"({FormatDuration(a.Length)})" };
                if (Math.Abs(a.Volume - 1) > 1e-9) info.Add("vol " + FormatNum(a.Volume));
                if (Math.Abs(a.MainVolume - 1) > 1e-9) info.Add(a.MainVolume <= 0 ? "replaces main" : "main " + FormatNum(a.MainVolume));
                dc.DrawText(Text(string.Join("  ", info), 11, dpi, TextBrush), new Point(r.X + 4, r.Y + 16));
                dc.Pop();
            }
        }
    }

    private void DrawSegmentWaveform(DrawingContext dc, Rect rect, int segStartFrame, Segment seg, WaveformData wave, double viewWidth)
    {
        if (!wave.HasSignal || seg.Length <= 0 || seg.SourceLength <= 0) return;
        double fps = Fps.Value;
        int loopFrames = Math.Max(1, seg.SpeedLength(seg.SourceLength));
        var (sn, sd) = seg.SpeedRatio;
        double speed = (double)sn / sd;

        DrawWaveformPolygon(dc, rect, viewWidth, (frame0, frame1) =>
        {
            // Timeline-local frames within this segment.
            double local0 = Math.Clamp(frame0 - segStartFrame, 0, seg.Length);
            double local1 = Math.Clamp(frame1 - segStartFrame, local0, seg.Length);
            if (local1 <= local0) return 0;

            int firstLoop = Math.Clamp((int)Math.Floor(local0 / loopFrames), 0, Math.Max(0, seg.Loops - 1));
            int lastLoop = Math.Clamp((int)Math.Floor(Math.Max(local0, local1 - 1e-6) / loopFrames), firstLoop, Math.Max(0, seg.Loops - 1));
            double peak = 0;
            for (int loop = firstLoop; loop <= lastLoop; loop++)
            {
                double loopStart = loop * (double)loopFrames;
                double a = Math.Max(local0, loopStart) - loopStart;
                double b = Math.Min(local1, loopStart + loopFrames) - loopStart;
                if (b <= a) continue;
                double t0 = (seg.In + a * speed) / fps;
                double t1 = (seg.In + b * speed) / fps;
                double p = wave.PeakInRange(t0, t1);
                if (p > peak) peak = p;
            }
            return peak;
        });
    }

    private void DrawAudioClipWaveform(DrawingContext dc, Rect rect, AudioClip clip, WaveformData wave, double viewWidth)
    {
        if (!wave.HasSignal || clip.Length <= 0) return;
        double fps = Fps.Value;

        DrawWaveformPolygon(dc, rect, viewWidth, (frame0, frame1) =>
        {
            double local0 = Math.Clamp(frame0 - clip.Start, 0, clip.Length);
            double local1 = Math.Clamp(frame1 - clip.Start, local0, clip.Length);
            if (local1 <= local0) return 0;
            double t0 = (clip.In + local0) / fps;
            double t1 = (clip.In + local1) / fps;
            return wave.PeakInRange(t0, t1);
        });
    }

    /// <summary>
    /// Draws a bottom-anchored silhouette across the visible portion of <paramref name="rect"/>,
    /// sampling the maximum peak covered by each screen pixel.
    /// </summary>
    private void DrawWaveformPolygon(DrawingContext dc, Rect rect, double viewWidth,
        Func<double, double, double> samplePeak)
    {
        double innerLeft = Math.Max(rect.Left + 0.5, LeftPad);
        double innerRight = Math.Min(rect.Right - 0.5, viewWidth);
        if (innerRight - innerLeft < 1) return;

        int xStart = (int)Math.Floor(innerLeft);
        int xEnd = (int)Math.Ceiling(innerRight);
        if (xEnd <= xStart) return;

        double bottom = rect.Bottom - 0.5;
        double maxH = Math.Max(1, rect.Height - 1);

        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            double firstX = Math.Max(innerLeft, xStart);
            g.BeginFigure(new Point(firstX, bottom), isFilled: true, isClosed: true);
            for (int x = xStart; x < xEnd; x++)
            {
                double px0 = Math.Max(innerLeft, x);
                double px1 = Math.Min(innerRight, x + 1);
                double f0 = FrameAt(px0);
                double f1 = FrameAt(px1);
                double peak = samplePeak(f0, f1);
                double y = bottom - peak * maxH;
                g.LineTo(new Point(px0, y), isStroked: false, isSmoothJoin: false);
                g.LineTo(new Point(px1, y), isStroked: false, isSmoothJoin: false);
            }
            g.LineTo(new Point(innerRight, bottom), isStroked: false, isSmoothJoin: false);
        }
        geo.Freeze();

        dc.PushClip(new RectangleGeometry(new Rect(rect.X + 0.5, rect.Y + 0.5, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1))));
        dc.DrawGeometry(WaveformBrush, null, geo);
        dc.Pop();
    }

    private void DrawItemFades(DrawingContext dc, Rect r, int fadeIn, int fadeOut)
    {
        var c = Color.FromRgb(0, 0, 0);
        if (fadeIn > 0) DrawFadeWedge(dc, r.X, Math.Min(r.Width, Math.Max(3, fadeIn * _ppf)), true, c, r.Y, r.Height);
        if (fadeOut > 0) DrawFadeWedge(dc, r.Right, Math.Min(r.Width, Math.Max(3, fadeOut * _ppf)), false, c, r.Y, r.Height);
    }

    private static string TransitionName(TransitionKind kind) => kind switch
    {
        TransitionKind.CutFadeIn => "Cut → FadeIn",
        TransitionKind.FadeOutCut => "FadeOut → Cut",
        TransitionKind.FadeOutFadeIn => "FadeOut → FadeIn",
        _ => kind.ToString(),
    };

    /// <summary>Triangle showing a fade: opaque colour at <paramref name="x"/>, transparent <paramref name="width"/> px away.</summary>
    private static void DrawFadeWedge(DrawingContext dc, double x, double width, bool toRight, Color c, double top, double height)
    {
        double x2 = toRight ? x + width : x - width;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(new Point(x, top), true, true);
            g.LineTo(new Point(x2, top), false, false);
            g.LineTo(new Point(x, top + height), false, false);
        }
        // Build the ramp from explicit points: the (colour, colour, angle) constructor anchors the
        // start point at the bounding box origin, so angle 180 lands the gradient axis outside the
        // box and the fade-out came out as a flat opaque fill instead of a ramp.
        var strong = Color.FromArgb(0xD0, c.R, c.G, c.B);
        var faint = Color.FromArgb(0x20, c.R, c.G, c.B);
        var brush = new LinearGradientBrush(toRight ? strong : faint, toRight ? faint : strong,
            new Point(0, 0), new Point(1, 0));
        // Keep the wedge inside the item: a 1 px pen is centred on the geometry, so an unclipped
        // triangle spills half a pixel past the clip's left/right edge.
        dc.PushClip(new RectangleGeometry(new Rect(toRight ? x : x2, top, width, height)));
        dc.DrawGeometry(brush, null, geo);
        dc.Pop();
    }

    private void DrawRuler(DrawingContext dc, double dpi)
    {
        var fps = Fps;
        double secPx = _ppf * fps.Value;
        // Pick a label step (seconds) so labels are at least ~90 px apart.
        double[] steps = [0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600];
        double step = steps.FirstOrDefault(s => s * secPx >= 90, 3600);
        bool frameTicks = _ppf >= 6;
        double minor = frameTicks ? 1.0 / fps.Value : step / 5;

        double t0 = Math.Floor(_scroll / fps.Value / minor) * minor;
        double tEnd = (_scroll + VisibleFrames) / fps.Value;
        for (double t = t0; t <= tEnd + minor; t += minor)
        {
            double x = XOf(t * fps.Value);
            if (x < LeftPad - 1) continue;
            bool major = Math.Abs(t / step - Math.Round(t / step)) < 1e-6;
            dc.DrawLine(TickPen, new Point(x, major ? 8 : 15), new Point(x, RulerHeight));
            if (major)
            {
                string label = step < 1 ? Timecode.Format(t) : FormatClock(t);
                dc.DrawText(Text(label, 10, dpi, TextBrush), new Point(x + 3, 1));
            }
        }
    }

    private static Color RgbColor(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);

    private static string FormatClock(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Round(s));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private static string FormatNum(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private string FormatDuration(int frames) => Fps.SecondsFor(frames).ToString("0.0", CultureInfo.InvariantCulture) + "s";

    private static FormattedText Text(string s, double size, double dpi, Brush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? new Typeface(Face.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal) : Face,
            size, brush, dpi);

    /// <summary>
    /// A group clip takes the colour of the first real video clip inside it (recursing through
    /// nested groups), so a scene sitting in a group still reads as that scene's footage.
    /// Falls back to <see cref="GroupBrush"/> when the group has no media clip.
    /// </summary>
    private Brush GroupBrushFor(Segment clip)
    {
        if (clip.GroupId is not { } id || _project?.FindGroup(id) is not { } group) return GroupBrush;
        return _project.FirstMedia(group.Content) is { } media ? SegmentBrush(media.Id, media.Kind) : GroupBrush;
    }

    private static readonly Dictionary<string, Brush> SegmentBrushes = [];

    /// <summary>
    /// Stable colour per media item so clips can be told apart at a glance. Media ids are
    /// sequential ("m1", "m2", …) and a polynomial hash maps those to neighbouring hues
    /// (m1/m2 differed by 1°), so the numeric suffix is stepped by the golden angle instead:
    /// successive items land far apart on the hue circle. Images are lighter and less
    /// saturated than videos so a still is still recognisable whatever its hue.
    /// </summary>
    private static Brush SegmentBrush(string mediaId, MediaKind? kind)
    {
        string key = mediaId + kind;
        if (SegmentBrushes.TryGetValue(key, out var b)) return b;
        uint noise = StableHash(mediaId);
        int index = NumericSuffix(mediaId);
        double hue = index > 0 ? index * 137.508 % 360 : noise % 360.0;
        bool image = kind == MediaKind.Image;
        // The hash also varies saturation/value so items that land on a similar hue still differ.
        double sat = (image ? 0.26 : 0.42) + (noise >> 10) % 13 / 100.0;
        double val = (image ? 0.60 : 0.46) + (noise >> 20) % 13 / 100.0;
        b = Frozen(new SolidColorBrush(FromHsv(hue, sat, val)));
        SegmentBrushes[key] = b;
        return b;
    }

    /// <summary>The trailing number of an id ("m12" → 12, "clip" → 0).</summary>
    private static int NumericSuffix(string id)
    {
        int start = 0;
        while (start < id.Length && !char.IsAsciiDigit(id[start])) start++;
        return int.TryParse(id.AsSpan(start), out int n) ? n : 0;
    }

    /// <summary>FNV-1a, for ids that are not the app's sequential "prefix + number" form.</summary>
    private static uint StableHash(string s)
    {
        uint h = 2166136261;
        foreach (char ch in s) h = (h ^ ch) * 16777619;
        return h;
    }

    private static Color FromHsv(double h, double s, double v)
    {
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = (h % 360) switch
        {
            < 60 => (c, x, 0.0), < 120 => (x, c, 0.0), < 180 => (0.0, c, x),
            < 240 => (0.0, x, c), < 300 => (x, 0.0, c), _ => (c, 0.0, x),
        };
        return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    // ---- Mouse ------------------------------------------------------------------------------------

    /// <summary>Item under the point and the edge grabbed: -1 = start edge, +1 = end edge, 0 = body.</summary>
    private (TimelineSel Item, int Edge) HitItem(Point p)
    {
        if (_project == null || p.X < HeaderWidth) return (TimelineSel.None, 0);
        var (group, lane) = RowAt(p.Y);
        var tl = Context!;
        IEnumerable<int> candidates = group switch
        {
            TimelineItemKind.Segment => Enumerable.Range(0, tl.Main.Count),
            TimelineItemKind.Overlay => Enumerable.Range(0, tl.Overlays.Count).Where(i => tl.Overlays[i].Lane == lane),
            TimelineItemKind.Text => Enumerable.Range(0, tl.Texts.Count).Where(i => tl.Texts[i].Lane == lane),
            TimelineItemKind.Audio => Enumerable.Range(0, tl.Audio.Count).Where(i => tl.Audio[i].Lane == lane),
            _ => [],
        };
        var items = candidates.Select(i => new TimelineSel(group, i)).ToList();

        TimelineSel best = TimelineSel.None;
        int bestEdge = 0;
        double bestDist = EdgeGrab;
        foreach (var it in items)
        {
            if (group == TimelineItemKind.Segment && !CanTrimSegment(tl.Main[it.Index])) continue;
            var r = ItemRect(it);
            if (r.Width < EdgeGrab * 3) continue; // too small to grab edges
            double d0 = Math.Abs(p.X - r.Left), d1 = Math.Abs(p.X - r.Right);
            // Main-track starts are fixed by preceding clips: trimming In moves the right
            // edge, not the grabbed edge. Keep In edits in the inspector instead.
            if (group != TimelineItemKind.Segment && d0 < bestDist) { best = it; bestEdge = -1; bestDist = d0; }
            if (d1 < bestDist) { best = it; bestEdge = 1; bestDist = d1; }
        }
        if (best.Kind != TimelineItemKind.None) return (best, bestEdge);

        if (group == TimelineItemKind.Segment)
        {
            int idx = Edits.HitTest(_project, (int)Math.Floor(FrameAt(p.X)), tl);
            return (idx >= 0 ? new TimelineSel(group, idx) : TimelineSel.None, 0);
        }
        // Later items draw on top: hit them first.
        for (int k = items.Count - 1; k >= 0; k--)
            if (ItemRect(items[k]).Contains(p)) return (items[k], 0);
        return (TimelineSel.None, 0);
    }

    /// <summary>Every item in the current timeline, in drawing order.</summary>
    private IEnumerable<TimelineSel> AllItems()
    {
        var tl = Context!;
        for (int i = 0; i < tl.Main.Count; i++) yield return new TimelineSel(TimelineItemKind.Segment, i);
        if (ShowOverlays)
            for (int i = 0; i < tl.Overlays.Count; i++) yield return new TimelineSel(TimelineItemKind.Overlay, i);
        for (int i = 0; i < tl.Texts.Count; i++) yield return new TimelineSel(TimelineItemKind.Text, i);
        for (int i = 0; i < tl.Audio.Count; i++) yield return new TimelineSel(TimelineItemKind.Audio, i);
    }

    private void ToggleMulti(TimelineSel item)
    {
        item = Validate(item);
        if (item.Kind == TimelineItemKind.None) return;
        if (!_multi.Add(item)) _multi.Remove(item);
        InvalidateVisual();
        UpdateAutomation();
        MultiSelectionChanged?.Invoke();
    }

    private void RebuildLassoSelection(Rect rect)
    {
        var next = new HashSet<TimelineSel>();
        foreach (var item in AllItems())
            if (ItemRect(item).IntersectsWith(rect)) next.Add(item);
        if (next.SetEquals(_multi)) return;
        _multi.Clear();
        foreach (var item in next) _multi.Add(item);
        MultiSelectionChanged?.Invoke();
        InvalidateVisual();
        UpdateAutomation();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Left || _project == null)
        {
            Focus();
            return;
        }

        // Hit-test before focus moves from an inspector field: committing that edit may
        // refresh/fit the timeline, but the click must still target what the user saw.
        var p = e.GetPosition(this);
        var (hit, edge) = p.Y < TrackTop ? (TimelineSel.None, 0) : HitItem(p);
        var selectedBefore = _sel;
        Focus();

        // A fast second click may land on a different item (or a debounced click may be
        // reported as a double-click). Only treat it as opening the item that was already
        // selected by the first click; otherwise select the new item normally.
        if (e.ClickCount == 2 && hit.Kind != TimelineItemKind.None && hit == selectedBefore)
        {
            ItemDoubleClicked?.Invoke(hit);
            e.Handled = true;
            return;
        }

        _downPos = p;
        _editStarted = false;
        _snapCandidates.Clear();
        _snapFrame = null;
        if (_multiSelect && p.Y >= TrackTop)
        {
            // Multi-select only feeds Group: dragging draws a lasso, a click toggles one item.
            if (e.ClickCount == 2 && hit.Kind == TimelineItemKind.Segment && Context!.Main[hit.Index].IsGroup)
            {
                ItemDoubleClicked?.Invoke(hit);
                e.Handled = true;
                return;
            }
            _lassoStart = p;
            _lassoDragged = false;
            _lassoHit = hit;
            _drag = DragKind.Lasso;
            CaptureMouse();
            e.Handled = true;
            return;
        }
        if (hit.Kind == TimelineItemKind.None)
        {
            _drag = DragKind.Scrub;
            if (p.Y >= TrackTop) SetSelected(TimelineSel.None);
            SeekRequested?.Invoke(FrameAtClamped(p.X));
        }
        else
        {
            SetSelected(hit);
            _dragItem = hit;
            RememberOriginal(hit);
            CaptureTrimGrowthBase(hit);
            _snapCandidates = BuildSnapCandidates(hit);
            _drag = edge < 0 ? DragKind.TrimIn : edge > 0 ? DragKind.TrimOut : DragKind.MovePending;
        }
        CaptureMouse();
        e.Handled = true;
    }

    private void RememberOriginal(TimelineSel s)
    {
        var tl = Context!;
        switch (s.Kind)
        {
            case TimelineItemKind.Segment:
                (_origIn, _origOut, _origLoops) = (tl.Main[s.Index].In, tl.Main[s.Index].Out, tl.Main[s.Index].Loops);
                (_origSegmentStart, _origSegmentLength) = (tl.LayoutMain().Starts[s.Index], tl.Main[s.Index].Length);
                break;
            case TimelineItemKind.Text: (_origStart, _origLength) = (tl.Texts[s.Index].Start, tl.Texts[s.Index].Length); break;
            case TimelineItemKind.Overlay:
            {
                var o = tl.Overlays[s.Index];
                (_origStart, _origIn, _origLength) = (o.Start, o.In, o.Length);
                break;
            }
            case TimelineItemKind.Audio:
                var a = tl.Audio[s.Index];
                (_origStart, _origLength) = (a.Start, a.Length);
                break;
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_drag == DragKind.None || _project == null)
        {
            Cursor = _multiSelect && p.Y >= TrackTop ? Cursors.Cross
                : HitItem(p).Edge != 0 ? Cursors.SizeWE : p.Y < TrackTop ? Cursors.Hand : null;
            return;
        }

        int d = (int)Math.Round((p.X - _downPos.X) / _ppf);
        switch (_drag)
        {
            case DragKind.Scrub:
                SeekRequested?.Invoke(FrameAtClamped(p.X));
                break;

            case DragKind.TrimIn:
            case DragKind.TrimOut:
            {
                bool startEdge = _drag == DragKind.TrimIn;
                int snappedDelta = SnapTrimDelta(startEdge, d, out int? snapTarget);
                Trim(startEdge, snappedDelta);
                ApplyTrimSnap(startEdge, snapTarget);
                break;
            }

            case DragKind.MovePending:
                if (Math.Abs(p.X - _downPos.X) > 5 || (_dragItem.Kind != TimelineItemKind.Segment && Math.Abs(p.Y - _downPos.Y) > 5))
                    _drag = DragKind.Move;
                break;

            case DragKind.Move when _dragItem.Kind == TimelineItemKind.Segment:
            {
                int ins = InsertionIndexAt(p.X);
                // Inserting right before/after itself is a no-op: hide the marker.
                _insertMarker = ins == _dragItem.Index || ins == _dragItem.Index + 1 ? -1 : ins;
                Cursor = Cursors.SizeAll;
                InvalidateVisual();
                break;
            }

            case DragKind.Move:
                MoveItem(d, p.Y);
                Cursor = Cursors.SizeAll;
                break;

            case DragKind.Lasso:
                if (!_lassoDragged && (Math.Abs(p.X - _lassoStart.X) > 3 || Math.Abs(p.Y - _lassoStart.Y) > 3))
                    _lassoDragged = true;
                if (_lassoDragged)
                {
                    var rect = new Rect(_lassoStart, p);
                    _lasso = rect;
                    RebuildLassoSelection(rect);
                    Cursor = Cursors.Cross;
                    InvalidateVisual();
                }
                break;
        }
    }

    /// <summary>
    /// Frames an edge trim may add: unrestricted growth within the viewport captured at drag start,
    /// plus 30 seconds of timeline content per real second beyond it. The visible allowance stays
    /// fixed throughout the drag so automatic zoom-out cannot feed back into the pointer→frame
    /// mapping and let a short drag add days of content.
    /// </summary>
    internal static long MaxTrimGrowthFrames(double elapsedSeconds, Rational fps, long visibleGrowthFrames = 0)
    {
        long visible = Math.Max(0, visibleGrowthFrames);
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds <= 0) return visible;
        double rate = elapsedSeconds * MaxTrimGrowthSecondsPerSecond * (fps.IsValid ? fps.Value : Rational.Fps30.Value);
        return visible + (long)Math.Floor(rate);
    }

    /// <summary>Captures the original edge, time and unrestricted on-screen growth allowance.</summary>
    private void CaptureTrimGrowthBase(TimelineSel s)
    {
        var tl = Context!;
        _trimStartedAt = Environment.TickCount64;
        // Use the grab position, just like OnMouseMove's delta, so even an off-centre edge grab
        // can follow the pointer all the way across a zoomed-out or scrolled view. Never recapture
        // this allowance after auto-fit: that would reintroduce runaway growth beyond the window.
        _trimVisibleGrowthFrames = (long)Math.Max(0, Math.Round((ActualWidth - _downPos.X) / _ppf));
        _trimGrowthBase = s.Kind switch
        {
            TimelineItemKind.Segment => _origLoops > 1 ? tl.Main[s.Index].Length : tl.Main[s.Index].Out,
            TimelineItemKind.Overlay => tl.Overlays[s.Index].Start + (long)tl.Overlays[s.Index].Length - 1,
            TimelineItemKind.Text => tl.Texts[s.Index].Start + (long)tl.Texts[s.Index].Length - 1,
            TimelineItemKind.Audio => tl.Audio[s.Index].Start + (long)tl.Audio[s.Index].Length - 1,
            _ => 0,
        };
    }

    /// <summary>
    /// Highest Out/timeline length/absolute end a right-edge trim may reach right now.
    /// <paramref name="sourceScale"/> converts timeline frames to source frames (a segment's speed);
    /// 1 for overlays, text, audio, loops and normal-speed segments.
    /// </summary>
    private long TrimGrowthLimit(double sourceScale = 1)
    {
        long frames = MaxTrimGrowthFrames((Environment.TickCount64 - _trimStartedAt) / 1000.0, Fps, _trimVisibleGrowthFrames);
        if (sourceScale != 1) frames = (long)Math.Floor(frames * sourceScale);
        return _trimGrowthBase + frames;
    }

    /// <summary>Keeps an end frame at or before the cap; returns the allowed length from <paramref name="start"/>.</summary>
    private int RateLimitedLength(int start, int length) =>
        (int)Math.Max(1, Math.Min((long)start + length - 1, TrimGrowthLimit()) - start + 1);

    private bool CanTrimSegment(Segment seg) =>
        !seg.IsGroup || Edits.GroupContentLength(_project!, seg) > 0;

    /// <summary>Live trim of the dragged item by <paramref name="d"/> frames from where the drag started.</summary>
    private void Trim(bool startEdge, int d)
    {
        var tl = Context!;
        switch (_dragItem.Kind)
        {
            case TimelineItemKind.Segment:
            {
                if (startEdge) return; // Main-track left-edge trimming is disabled.
                var seg = tl.Main[_dragItem.Index];
                if (!CanTrimSegment(seg)) return;
                if (_origLoops > 1)
                {
                    // A looped segment (e.g. a freeze frame): the right edge changes the number
                    // of plays in whole steps; the source range stays as it is.
                    int per = Math.Max(1, seg.SpeedLength(seg.SourceLength));
                    int newLoops = Math.Max(1, (int)Math.Round((double)(_origLoops * per + d) / per));
                    // Loop count has no source limit: cap the timeline length it may grow to.
                    newLoops = (int)Math.Max(1, Math.Min(newLoops, TrimGrowthLimit() / per));
                    if (newLoops == seg.Loops) return;
                    StartEdit("Change loop count");
                    seg.Loops = newLoops;
                    break;
                }
                // Timeline frames to source frames: a sped-up segment moves its out point faster.
                int sd = (int)Math.Round(d * (seg.Speed > 0 ? seg.Speed : 1));
                // A group clip can only show frames its contents actually have.
                int max = seg.IsGroup
                    ? Math.Max(seg.In, Edits.GroupContentLength(_project!, seg) - 1)
                    : _project!.FindMedia(seg.MediaId)?.FramesAt(Fps) is int total ? total - 1 : int.MaxValue;
                int newIn = seg.In;
                int newOut = Math.Clamp(_origOut + sd, _origIn, max);
                // Beyond the initial viewport, cap growth to prevent automatic zoom-out feedback.
                // This applies to media, groups and blank clips; a sped-up segment's source Out
                // moves faster than its timeline length.
                var ratio = seg.SpeedRatio;
                newOut = (int)Math.Min(newOut, TrimGrowthLimit((double)ratio.Num / ratio.Den));
                // Keep at least one timeline frame (very high speeds can round a short range to 0).
                if (seg.SpeedLength(newOut - newIn + 1) < 1) return;
                if (newIn == seg.In && newOut == seg.Out) return;
                StartEdit("Trim segment");
                (seg.In, seg.Out) = (newIn, newOut);
                break;
            }
            case TimelineItemKind.Overlay:
            {
                // The in point is never touched by a drag (the inspector owns it). The start edge
                // only moves the start (the end stays put, so the length follows); the end edge
                // only changes the length. Both are limited by the source left after the in point.
                var o = tl.Overlays[_dragItem.Index];
                int sourceMax = Edits.OverlayMaxLength(_project!, o);
                int endMax = MaxItemEnd;
                var (newStart, newLength) = Edits.TrimPinnedIn(_origStart, _origLength, d,
                    startEdge, sourceMax, endMax);
                if (!startEdge) newLength = RateLimitedLength(newStart, newLength);
                if (newStart == o.Start && newLength == o.Length) return;
                StartEdit("Trim overlay");
                Edits.TrimOverlayStart(o, newStart, newLength);   // keyframes stay fixed on the timeline
                break;
            }
            case TimelineItemKind.Text:
            {
                var t = tl.Texts[_dragItem.Index];
                // Text has no source length, so only the end of the video limits it.
                int endMax = MaxItemEnd;
                var (newStart, newLength) = Edits.TrimPinnedIn(_origStart, _origLength, d,
                    startEdge, int.MaxValue, endMax);
                if (!startEdge) newLength = RateLimitedLength(newStart, newLength);
                if (newStart == t.Start && newLength == t.Length) return;
                StartEdit("Trim text");
                Edits.TrimOverlayStart(t, newStart, newLength);
                break;
            }
            case TimelineItemKind.Audio:
            {
                var a = tl.Audio[_dragItem.Index];
                int sourceMax = Edits.AudioMaxLength(_project!, a);
                int endMax = MaxItemEnd;
                var (newStart, newLength) = Edits.TrimPinnedIn(_origStart, _origLength, d,
                    startEdge, sourceMax, endMax);
                if (!startEdge) newLength = RateLimitedLength(newStart, newLength);
                int newOut = a.In + newLength - 1;
                if (newStart == a.Start && newOut == a.Out) return;
                StartEdit("Trim audio clip");
                (a.Start, a.Out) = (newStart, newOut);
                break;
            }
        }
        Edited?.Invoke();
        InvalidateVisual();
    }

    /// <summary>Live move of an overlay / text item / audio clip: start by <paramref name="d"/> frames, lane from the mouse row.</summary>
    private void MoveItem(int d, double y)
    {
        var tl = Context!;
        int curStart, curLane, curLength;
        switch (_dragItem.Kind)
        {
            case TimelineItemKind.Overlay:
                (curStart, curLane, curLength) = (tl.Overlays[_dragItem.Index].Start, tl.Overlays[_dragItem.Index].Lane,
                    tl.Overlays[_dragItem.Index].Length);
                break;
            case TimelineItemKind.Text:
                (curStart, curLane, curLength) = (tl.Texts[_dragItem.Index].Start, tl.Texts[_dragItem.Index].Lane,
                    tl.Texts[_dragItem.Index].Length);
                break;
            default:
                (curStart, curLane, curLength) = (tl.Audio[_dragItem.Index].Start, tl.Audio[_dragItem.Index].Lane,
                    tl.Audio[_dragItem.Index].Length);
                break;
        }

        // Don't drag an item past the end of the video. An item that is already too long, or was
        // put past the end in the inspector, can still be dragged back in but not further out.
        int desiredStart = _origStart + d;
        int start = Math.Max(0, desiredStart);
        int? snapEdge = null;
        bool snapAtEnd = false;
        if (!SnapDisabled && _snapCandidates.Count > 0 &&
            TimelineSnap.TrySnapSpan(desiredStart, curLength, _snapCandidates, SnapThresholdFrames,
                out int snappedStart, out int snappedTo))
        {
            start = snappedStart;
            snapEdge = snappedTo;
            snapAtEnd = snappedTo != snappedStart;
        }
        long maxStart = Math.Max(_origStart, (long)MaxItemEnd - curLength + 1);
        if (start > maxStart) start = (int)Math.Max(0, maxStart);
        if (start < 0) start = 0;
        if (snapEdge is int edge)
        {
            int actual = snapAtEnd ? start + curLength : start;
            if (actual != edge) snapEdge = null;
        }
        _snapFrame = snapEdge;

        // Lane from the mouse row within the item's own group; past the last lane = a new lane.
        int lanes = _dragItem.Kind switch
        {
            TimelineItemKind.Overlay => OverlayLanes,
            TimelineItemKind.Text => TextLanes,
            _ => AudioLanes,
        };
        double top = _dragItem.Kind switch
        {
            TimelineItemKind.Overlay => OverlayTop(0),
            TimelineItemKind.Text => TextTop(0),
            _ => AudioTop(0),
        };
        double pitch = (_dragItem.Kind switch
        {
            TimelineItemKind.Overlay => OverlayLaneHeight,
            TimelineItemKind.Text => TextLaneHeight,
            _ => AudioLaneHeight,
        }) + LaneGap;
        int lane = Math.Clamp((int)Math.Floor((y - top) / pitch), 0, lanes);
        if (lane == lanes)
        {
            // Don't leave the current lane empty (that would just add empty lanes while dragging).
            int othersOnLane = _dragItem.Kind switch
            {
                TimelineItemKind.Overlay => tl.Overlays.Count(o => o.Lane == curLane),
                TimelineItemKind.Text => tl.Texts.Count(t => t.Lane == curLane),
                _ => tl.Audio.Count(a => a.Lane == curLane),
            };
            if (othersOnLane <= 1) lane = lanes - 1;
        }
        if (start == curStart && lane == curLane)
        {
            InvalidateVisual();   // the snap guide may still have changed
            return;
        }

        switch (_dragItem.Kind)
        {
            case TimelineItemKind.Overlay:
                StartEdit("Move overlay");
                (tl.Overlays[_dragItem.Index].Start, tl.Overlays[_dragItem.Index].Lane) = (start, lane);
                break;
            case TimelineItemKind.Text:
                StartEdit("Move text");
                (tl.Texts[_dragItem.Index].Start, tl.Texts[_dragItem.Index].Lane) = (start, lane);
                break;
            default:
                StartEdit("Move audio clip");
                (tl.Audio[_dragItem.Index].Start, tl.Audio[_dragItem.Index].Lane) = (start, lane);
                break;
        }
        if (lane != curLane) UpdateHeight();
        Edited?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (_drag == DragKind.None) return;
        var p = e.GetPosition(this);
        var drag = _drag;
        _drag = DragKind.None;
        ReleaseMouseCapture();
        Cursor = null;

        if (_project == null) return;
        if (drag == DragKind.Lasso)
        {
            if (!_lassoDragged)
            {
                if (_lassoHit.Kind != TimelineItemKind.None) ToggleMulti(_lassoHit);
                else ClearMultiSelection();
            }
            _lasso = null;
            _lassoDragged = false;
            InvalidateVisual();
            return;
        }
        if (drag == DragKind.MovePending)
        {
            SeekRequested?.Invoke(FrameAtClamped(p.X));
        }
        else if (drag == DragKind.Move && _dragItem.Kind == TimelineItemKind.Segment && _insertMarker >= 0)
        {
            int from = _dragItem.Index;
            int to = _insertMarker > from ? _insertMarker - 1 : _insertMarker;
            StartEdit("Move segment");
            Edits.Move(_project, from, to, Context);
            SetSelected(new TimelineSel(TimelineItemKind.Segment, to));
            Edited?.Invoke();
        }
        EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag == DragKind.None) return;
        _drag = DragKind.None;
        _lasso = null;
        EndDrag();
    }

    private void EndDrag()
    {
        _insertMarker = -1;
        _snapFrame = null;
        _snapCandidates.Clear();
        UpdateHeight();
        InvalidateVisual();
        if (_editStarted) EditCompleted?.Invoke();
        _editStarted = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            Zoom(e.Delta > 0 ? 1.25 : 0.8, e.GetPosition(this).X);
        else
            ScrollFrames = _scroll - e.Delta / 120.0 * VisibleFrames * 0.1;
        e.Handled = true;
    }

    private void StartEdit(string label)
    {
        if (_editStarted) return;
        _editStarted = true;
        EditStarting?.Invoke(label);
    }

    private static bool SnapDisabled => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

    /// <summary>Snap distance converted to frames for the current zoom.</summary>
    private double SnapThresholdFrames => TimelineSnap.Pixels / _ppf;

    private List<int> BuildSnapCandidates(TimelineSel exclude) => _project == null
        ? []
        : TimelineSnap.BuildCandidates(Context!, _playhead, ShowOverlays, exclude);

    /// <summary>
    /// Adjusts a trim delta so the moving edge lands on a nearby item edge (or the playhead).
    /// The caller passes the snapped target to <see cref="ApplyTrimSnap"/> afterwards, because
    /// source-length and end-of-video clamps can make the actual edge miss it.
    /// </summary>
    private int SnapTrimDelta(bool startEdge, int d, out int? snapTarget)
    {
        snapTarget = null;
        if (SnapDisabled || _snapCandidates.Count == 0 || _dragItem.Kind == TimelineItemKind.None) return d;

        int baseEdge;
        switch (_dragItem.Kind)
        {
            case TimelineItemKind.Segment:
                // Left-edge trims are disabled on the main track, and looped clips change the
                // edge in whole playback steps (arbitrary frames would not line up).
                if (startEdge || _origLoops > 1) return d;
                baseEdge = _origSegmentStart + _origSegmentLength;
                break;
            case TimelineItemKind.Overlay:
            case TimelineItemKind.Text:
            case TimelineItemKind.Audio:
                baseEdge = startEdge ? _origStart : _origStart + _origLength;
                break;
            default:
                return d;
        }

        if (!TimelineSnap.TrySnap(baseEdge + d, _snapCandidates, SnapThresholdFrames, out int snapped)) return d;
        snapTarget = snapped;
        return snapped - baseEdge;
    }

    /// <summary>Shows the guide only when the applied edge really landed on the snapped frame.</summary>
    private void ApplyTrimSnap(bool startEdge, int? target)
    {
        _snapFrame = null;
        if (target is int wanted && Context is { } tl)
        {
            int actual = _dragItem.Kind switch
            {
                TimelineItemKind.Segment => tl.LayoutMain().Starts[_dragItem.Index] + tl.Main[_dragItem.Index].Length,
                TimelineItemKind.Overlay => startEdge ? tl.Overlays[_dragItem.Index].Start : tl.Overlays[_dragItem.Index].Start + tl.Overlays[_dragItem.Index].Length,
                TimelineItemKind.Text => startEdge ? tl.Texts[_dragItem.Index].Start : tl.Texts[_dragItem.Index].Start + tl.Texts[_dragItem.Index].Length,
                TimelineItemKind.Audio => startEdge ? tl.Audio[_dragItem.Index].Start : tl.Audio[_dragItem.Index].Start + tl.Audio[_dragItem.Index].Length,
                _ => -1,
            };
            if (actual == wanted) _snapFrame = wanted;
        }
        InvalidateVisual();
    }

    /// <summary>Snaps a media drop's start frame; the guide follows while the pointer is over the lane.</summary>
    private int SnapDropFrame(int frame)
    {
        if (SnapDisabled || _project == null) return frame;
        _snapCandidates = BuildSnapCandidates(TimelineSel.None);
        if (!TimelineSnap.TrySnap(frame, _snapCandidates, SnapThresholdFrames, out int snapped)) return frame;
        _snapFrame = snapped;
        return snapped;
    }

    private void SetSelected(TimelineSel s)
    {
        s = Validate(s);
        if (_sel == s) return;
        _sel = s;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    /// <summary>
    /// Keyboard selection (Up/Down) through every timeline item in row order: main-track
    /// segments left to right, then overlay lanes, text lanes and audio lanes (top lane first,
    /// items by start frame). With nothing selected it starts at the segment under the
    /// playhead (or the first item). Scrolls the new item into view.
    /// </summary>
    public void SelectAdjacentItem(int direction)
    {
        if (_project == null) return;
        var tl = Context!;
        var (starts, _) = tl.LayoutMain();
        // (selection, start, length) in keyboard order.
        var items = new List<(TimelineSel Sel, int Start, int Length)>();
        for (int i = 0; i < tl.Main.Count; i++)
            items.Add((new TimelineSel(TimelineItemKind.Segment, i), starts[i], tl.Main[i].Length));
        if (ShowOverlays)
            items.AddRange(tl.Overlays.Select((o, i) => (o, i)).OrderBy(x => x.o.Lane).ThenBy(x => x.o.Start).ThenBy(x => x.i)
                .Select(x => (new TimelineSel(TimelineItemKind.Overlay, x.i), x.o.Start, x.o.Length)));
        items.AddRange(tl.Texts.Select((t, i) => (t, i)).OrderBy(x => x.t.Lane).ThenBy(x => x.t.Start).ThenBy(x => x.i)
            .Select(x => (new TimelineSel(TimelineItemKind.Text, x.i), x.t.Start, x.t.Length)));
        items.AddRange(tl.Audio.Select((a, i) => (a, i)).OrderBy(x => x.a.Lane).ThenBy(x => x.a.Start).ThenBy(x => x.i)
            .Select(x => (new TimelineSel(TimelineItemKind.Audio, x.i), x.a.Start, x.a.Length)));
        if (items.Count == 0) return;

        int pos = items.FindIndex(x => x.Sel == _sel);
        if (pos >= 0) pos = Math.Clamp(pos + direction, 0, items.Count - 1);
        else
        {
            pos = 0;
            for (int i = 0; i < tl.Main.Count; i++) if (starts[i] <= _playhead) pos = i;
        }
        var (sel, start, length) = items[pos];
        SetSelected(sel);
        int end = start + length;
        if (ActualWidth > 0 && (end < _scroll || start > _scroll + VisibleFrames))
            ScrollFrames = Math.Max(0, start - VisibleFrames * 0.1);
    }

    // ---- Drop from media bin ----------------------------------------------------------------------

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        // Files from Explorer: accepted on the video track only (it looks like a bin-media drop:
        // an insertion line, no length). Elsewhere the window handler imports them into the bin.
        if (!e.Data.GetDataPresent(MediaDragFormat))
        {
            HandleFileDragOver(e);
            return;
        }
        _fileDropFiles = null;
        var media = e.Data.GetData(MediaDragFormat) is string id ? _project?.FindMedia(id) : null;
        var p = e.GetPosition(this);
        var (group, lane) = RowAt(p.Y);
        _insertMarker = -1;
        _audioDropMarker = null;
        _overlayDropMarker = null;
        _snapFrame = null;
        e.Effects = DragDropEffects.None;
        if (media != null && group == TimelineItemKind.Audio && media.CanProvideAudio)
        {
            int frames = media.FramesAt(Fps) ?? _project?.Settings.DefaultImageFrames ?? 1;
            _audioDropMarker = (lane, SnapDropFrame(Math.Max(0, (int)Math.Round(FrameAt(p.X)))), frames);
            e.Effects = DragDropEffects.Copy;
        }
        else if (media != null && group == TimelineItemKind.Overlay && media.Kind != MediaKind.Audio)
        {
            int frames = media.FramesAt(Fps) ?? _project?.Settings.DefaultImageFrames ?? 1;
            _overlayDropMarker = (lane, SnapDropFrame(Math.Max(0, (int)Math.Round(FrameAt(p.X)))), frames);
            e.Effects = DragDropEffects.Copy;
        }
        else if (media != null && group is TimelineItemKind.Segment or TimelineItemKind.None && media.Kind != MediaKind.Audio && p.Y < OverlayTop(0))
        {
            _insertMarker = InsertionIndexAt(p.X);
            e.Effects = DragDropEffects.Copy;
        }
        InvalidateVisual();
        e.Handled = true;
    }

    /// <summary>Shows the insertion line for Explorer files over the video track, nothing elsewhere.</summary>
    private void HandleFileDragOver(DragEventArgs e)
    {
        _fileDropFiles = null;
        // Drop the line when the drag leaves the video track (bin drops simply redraw it).
        if (_insertMarker >= 0)
        {
            _insertMarker = -1;
            InvalidateVisual();
        }
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var p = e.GetPosition(this);
        var (group, _) = RowAt(p.Y);
        // Project files open instead of importing, so leave those to the window handler.
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } files ||
            files.Any(f => Path.GetExtension(f).Equals(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))) return;
        if (group is not (TimelineItemKind.Segment or TimelineItemKind.None) || p.Y >= OverlayTop(0)) return;
        _fileDropFiles = files;
        _insertMarker = InsertionIndexAt(p.X);
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        _fileDropFiles = null;
        _insertMarker = -1;
        _audioDropMarker = null;
        _overlayDropMarker = null;
        _snapFrame = null;
        _snapCandidates.Clear();
        InvalidateVisual();
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        int insert = _insertMarker;
        var audio = _audioDropMarker;
        var overlay = _overlayDropMarker;
        var files = _fileDropFiles;
        _fileDropFiles = null;
        _insertMarker = -1;
        _audioDropMarker = null;
        _overlayDropMarker = null;
        _snapFrame = null;
        _snapCandidates.Clear();
        InvalidateVisual();
        if (files != null)
        {
            if (insert >= 0) FilesDropped?.Invoke(files, insert);
            e.Handled = true;
            return;
        }
        if (e.Data.GetData(MediaDragFormat) is not string id) return;
        if (audio is { } a) AudioDropped?.Invoke(id, a.Lane, a.Frame);
        else if (overlay is { } ov) OverlayDropped?.Invoke(id, ov.Lane, ov.Frame);
        else if (insert >= 0) MediaDropped?.Invoke(id, insert);
        e.Handled = true;
    }
}
