using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AvsEditor.Core;
using AvsEditor.Core.Model;

namespace AvsEditor.App.Controls;

/// <summary>Custom-drawn main-track timeline: ruler, segments, transitions, playhead; trim/move/drop editing.</summary>
public sealed class TimelineView : FrameworkElement
{
    public const string MediaDragFormat = "AvsEditor.MediaId";

    private const double RulerHeight = 22;
    private const double TrackTop = 30;
    private const double TrackHeight = 58;
    private const double EdgeGrab = 6;
    private const double LeftPad = 8;

    private Project? _project;
    private int _playhead;
    private int _selected = -1;
    private double _ppf = 1;        // pixels per frame
    private double _scroll;         // first visible frame
    private bool _autoFit = true;

    private enum DragKind { None, Scrub, TrimIn, TrimOut, MovePending, Move }
    private DragKind _drag;
    private int _dragIndex;
    private Point _downPos;
    private int _origIn, _origOut;
    private bool _editStarted;
    private int _insertMarker = -1;  // insertion index while moving/dropping

    public TimelineView()
    {
        Focusable = true;
        AllowDrop = true;
        ClipToBounds = true;
        Height = TrackTop + TrackHeight + 10;
    }

    // ---- Events -----------------------------------------------------------------------

    public event Action<int>? SeekRequested;
    public event Action<int>? SelectionChanged;
    /// <summary>About to modify the project (take an undo checkpoint). Arg = label.</summary>
    public event Action<string>? EditStarting;
    /// <summary>The project was modified live (during a drag).</summary>
    public event Action? Edited;
    /// <summary>A drag edit finished (regenerate preview).</summary>
    public event Action? EditCompleted;
    public event Action<int>? SegmentDoubleClicked;
    /// <summary>Media dropped from the bin: (mediaId, insertion index).</summary>
    public event Action<string, int>? MediaDropped;
    public event Action? ViewChanged;

    // ---- Properties ---------------------------------------------------------------------

    public Project? Project
    {
        get => _project;
        set { _project = value; Refresh(); }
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
        }
    }

    public int SelectedIndex
    {
        get => _selected;
        set
        {
            int v = _project == null ? -1 : Math.Clamp(value, -1, _project.Timeline.Main.Count - 1);
            if (_selected == v) return;
            _selected = v;
            InvalidateVisual();
        }
    }

    public int Length => _project?.Timeline.LayoutMain().Length ?? 0;
    /// <summary>Total scrollable extent in frames (timeline + some slack).</summary>
    public double ExtentFrames => Math.Max(Length * 1.05 + 30, VisibleFrames);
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

    /// <summary>Call after the project changed.</summary>
    public void Refresh()
    {
        if (_project == null || _selected >= _project.Timeline.Main.Count) _selected = -1;
        if (_autoFit) FitAll(raise: false);
        InvalidateVisual();
        ViewChanged?.Invoke();
    }

    public void FitAll(bool raise = true)
    {
        _autoFit = true;
        double frames = Math.Max(Length, 30 * 10);
        _ppf = Math.Max(0.0005, (Math.Max(100, ActualWidth) - LeftPad - 20) / frames);
        _scroll = 0;
        InvalidateVisual();
        if (raise) ViewChanged?.Invoke();
    }

    public void Zoom(double factor, double aroundX)
    {
        double f = FrameAt(aroundX);
        _autoFit = false;
        _ppf = Math.Clamp(_ppf * factor, 0.0005, 40);
        _scroll = f - (aroundX - LeftPad) / _ppf;
        ScrollFrames = _scroll; // clamps + raises
    }

    private void EnsureVisible(int frame)
    {
        if (ActualWidth <= 0) return;
        if (frame < _scroll || frame > _scroll + VisibleFrames * 0.98)
        {
            ScrollFrames = Math.Max(0, frame - VisibleFrames * 0.1);
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (_autoFit) FitAll();
    }

    // ---- Geometry -----------------------------------------------------------------------------

    private double XOf(double frame) => LeftPad + (frame - _scroll) * _ppf;
    private double FrameAt(double x) => _scroll + (x - LeftPad) / _ppf;
    private int FrameAtClamped(double x) => Math.Clamp((int)Math.Floor(FrameAt(x)), 0, Math.Max(0, Length - 1));

    private Rational Fps => _project?.Settings.Fps is { IsValid: true } f ? f : Rational.Fps30;

    /// <summary>Insertion index (0..Count) for a drop at x, based on segment midpoints.</summary>
    private int InsertionIndexAt(double x)
    {
        if (_project == null) return 0;
        var (starts, _) = _project.Timeline.LayoutMain();
        var main = _project.Timeline.Main;
        double f = FrameAt(x);
        for (int i = 0; i < main.Count; i++)
            if (f < starts[i] + main[i].Length / 2.0) return i;
        return main.Count;
    }

    private double InsertionX(int index)
    {
        if (_project == null) return LeftPad;
        var (starts, length) = _project.Timeline.LayoutMain();
        return XOf(index < starts.Length ? starts[index] : length);
    }

    // ---- Rendering ------------------------------------------------------------------------------

    private static readonly Typeface Face = new("Segoe UI");
    private static readonly Brush Bg = Frozen(new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1C)));
    private static readonly Brush RulerBg = Frozen(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2D)));
    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)));
    private static readonly Pen TickPen = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x77, 0x77, 0x77)), 1));
    private static readonly Pen PlayheadPen = Frozen(new Pen(Brushes.Red, 1.5));
    private static readonly Pen SelectPen = Frozen(new Pen(Brushes.White, 2));
    private static readonly Pen SegPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), 1));
    private static readonly Pen InsertPen = Frozen(new Pen(Brushes.Gold, 3));
    private static readonly Brush DissolveBrush = Frozen(new LinearGradientBrush(
        Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF), 0));

    private static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Bg, null, new Rect(0, 0, w, h));
        dc.DrawRectangle(RulerBg, null, new Rect(0, 0, w, RulerHeight));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        DrawRuler(dc, w, dpi);

        if (_project == null || _project.Timeline.Main.Count == 0)
        {
            var ft = Text("Drag media here from the bin, or select media and press “Add to timeline”.", 12, dpi, TextBrush);
            dc.DrawText(ft, new Point(LeftPad + 6, TrackTop + TrackHeight / 2 - ft.Height / 2));
            DrawInsertMarker(dc);
            return;
        }

        var main = _project.Timeline.Main;
        var (starts, length) = _project.Timeline.LayoutMain();

        for (int i = 0; i < main.Count; i++)
        {
            var seg = main[i];
            double x0 = XOf(starts[i]), x1 = XOf(starts[i] + seg.Length);
            if (x1 < 0 || x0 > w) continue;
            var media = _project.FindMedia(seg.MediaId);
            var rect = new Rect(x0, TrackTop, Math.Max(1, x1 - x0), TrackHeight);
            dc.DrawRectangle(SegmentBrush(seg.MediaId, media?.Kind), SegPen, rect);

            // Label: name + length, clipped to the segment.
            if (rect.Width > 24)
            {
                dc.PushClip(new RectangleGeometry(new Rect(rect.X + 3, rect.Y, rect.Width - 6, rect.Height)));
                string name = seg.Label is { Length: > 0 } l ? l : media?.FileName ?? "(missing media)";
                dc.DrawText(Text(name, 12, dpi, Brushes.White, bold: true), new Point(rect.X + 5, rect.Y + 4));
                dc.DrawText(Text($"{seg.In}–{seg.Out}  ({FormatDuration(seg.Length)})", 11, dpi, TextBrush), new Point(rect.X + 5, rect.Y + 22));
                if (seg.Fit is { } fit) dc.DrawText(Text(fit.ToString().ToLowerInvariant(), 10, dpi, TextBrush), new Point(rect.X + 5, rect.Y + 39));
                dc.Pop();
            }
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
                var c = Color.FromRgb((byte)(t.Color >> 16), (byte)(t.Color >> 8), (byte)t.Color);
                DrawFadeWedge(dc, end, fw, toRight: false, c);
                DrawFadeWedge(dc, end, fw, toRight: true, c);
            }
        }

        // Global fades.
        var tl = _project.Timeline;
        var fadeColor = Color.FromRgb((byte)(tl.FadeColor >> 16), (byte)(tl.FadeColor >> 8), (byte)tl.FadeColor);
        if (tl.FadeInFrames > 0) DrawFadeWedge(dc, XOf(0), Math.Max(3, tl.FadeInFrames * _ppf), toRight: true, fadeColor);
        if (tl.FadeOutFrames > 0) DrawFadeWedge(dc, XOf(length), Math.Max(3, tl.FadeOutFrames * _ppf), toRight: false, fadeColor);

        if (_selected >= 0 && _selected < main.Count)
        {
            double x0 = XOf(starts[_selected]), x1 = XOf(starts[_selected] + main[_selected].Length);
            dc.DrawRectangle(null, SelectPen, new Rect(x0 + 1, TrackTop + 1, Math.Max(1, x1 - x0 - 2), TrackHeight - 2));
        }

        DrawInsertMarker(dc);

        // Playhead.
        double px = XOf(_playhead);
        if (px >= 0 && px <= w)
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

    private void DrawInsertMarker(DrawingContext dc)
    {
        if (_insertMarker < 0) return;
        double x = InsertionX(_insertMarker);
        dc.DrawLine(InsertPen, new Point(x, TrackTop - 4), new Point(x, TrackTop + TrackHeight + 4));
    }

    /// <summary>Triangle showing a fade: opaque colour at <paramref name="x"/>, transparent <paramref name="width"/> px away.</summary>
    private static void DrawFadeWedge(DrawingContext dc, double x, double width, bool toRight, Color c)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            double x2 = toRight ? x + width : x - width;
            g.BeginFigure(new Point(x, TrackTop), true, true);
            g.LineTo(new Point(x2, TrackTop), false, false);
            g.LineTo(new Point(x, TrackTop + TrackHeight), false, false);
        }
        var brush = new LinearGradientBrush(Color.FromArgb(0xD0, c.R, c.G, c.B), Color.FromArgb(0x20, c.R, c.G, c.B),
            toRight ? 0 : 180);
        var outline = new Pen(new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)), 1);
        dc.DrawGeometry(brush, outline, geo);
    }

    private void DrawRuler(DrawingContext dc, double w, double dpi)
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
            if (x < 0) continue;
            bool major = Math.Abs(t / step - Math.Round(t / step)) < 1e-6;
            dc.DrawLine(TickPen, new Point(x, major ? 8 : 15), new Point(x, RulerHeight));
            if (major)
            {
                string label = step < 1 ? Timecode.Format(t) : FormatClock(t);
                dc.DrawText(Text(label, 10, dpi, TextBrush), new Point(x + 3, 1));
            }
        }
    }

    private static string FormatClock(double s)
    {
        var t = TimeSpan.FromSeconds(Math.Round(s));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private string FormatDuration(int frames) => Fps.SecondsFor(frames).ToString("0.0", CultureInfo.InvariantCulture) + "s";

    private static FormattedText Text(string s, double size, double dpi, Brush brush, bool bold = false) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            bold ? new Typeface(Face.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal) : Face,
            size, brush, dpi);

    private static readonly Dictionary<string, Brush> SegmentBrushes = [];

    private static Brush SegmentBrush(string mediaId, MediaKind? kind)
    {
        string key = mediaId + kind;
        if (SegmentBrushes.TryGetValue(key, out var b)) return b;
        // Stable colour per media item; images are greener, video bluish.
        int hash = 0;
        foreach (char ch in mediaId) hash = hash * 31 + ch;
        double hue = kind == MediaKind.Image ? 110 + Math.Abs(hash % 50) : 195 + Math.Abs(hash % 70);
        b = Frozen(new SolidColorBrush(FromHsv(hue, 0.45, 0.55)));
        SegmentBrushes[key] = b;
        return b;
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

    /// <summary>(segment index, edge) under the point. Edge: -1 = in-edge, +1 = out-edge, 0 = body.</summary>
    private (int Index, int Edge) HitSegment(Point p)
    {
        if (_project == null || p.Y < TrackTop || p.Y > TrackTop + TrackHeight) return (-1, 0);
        var main = _project.Timeline.Main;
        var (starts, _) = _project.Timeline.LayoutMain();
        int best = -1, bestEdge = 0;
        double bestDist = EdgeGrab;
        for (int i = 0; i < main.Count; i++)
        {
            double x0 = XOf(starts[i]), x1 = XOf(starts[i] + main[i].Length);
            if (x1 - x0 < EdgeGrab * 3) continue; // too small to grab edges
            double d0 = Math.Abs(p.X - x0), d1 = Math.Abs(p.X - x1);
            if (d0 < bestDist) { best = i; bestEdge = -1; bestDist = d0; }
            if (d1 < bestDist) { best = i; bestEdge = 1; bestDist = d1; }
        }
        if (best >= 0) return (best, bestEdge);
        return (Edits.HitTest(_project, (int)Math.Floor(FrameAt(p.X))), 0);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.ChangedButton != MouseButton.Left || _project == null) return;
        var p = e.GetPosition(this);

        if (e.ClickCount == 2)
        {
            var (idx, _) = HitSegment(p);
            if (idx >= 0) SegmentDoubleClicked?.Invoke(idx);
            e.Handled = true;
            return;
        }

        _downPos = p;
        _editStarted = false;
        if (p.Y < TrackTop)
        {
            _drag = DragKind.Scrub;
            SeekRequested?.Invoke(FrameAtClamped(p.X));
        }
        else
        {
            var (idx, edge) = HitSegment(p);
            if (idx < 0)
            {
                _drag = DragKind.Scrub;
                SetSelected(-1);
                SeekRequested?.Invoke(FrameAtClamped(p.X));
            }
            else
            {
                SetSelected(idx);
                _dragIndex = idx;
                var seg = _project.Timeline.Main[idx];
                _origIn = seg.In;
                _origOut = seg.Out;
                _drag = edge < 0 ? DragKind.TrimIn : edge > 0 ? DragKind.TrimOut : DragKind.MovePending;
            }
        }
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_drag == DragKind.None || _project == null)
        {
            Cursor = HitSegment(p).Edge != 0 ? Cursors.SizeWE : p.Y < TrackTop ? Cursors.Hand : null;
            return;
        }

        switch (_drag)
        {
            case DragKind.Scrub:
                SeekRequested?.Invoke(FrameAtClamped(p.X));
                break;

            case DragKind.TrimIn:
            case DragKind.TrimOut:
            {
                var seg = _project.Timeline.Main[_dragIndex];
                var media = _project.FindMedia(seg.MediaId);
                int max = media?.FramesAt(Fps) is int total ? total - 1 : int.MaxValue;
                int d = (int)Math.Round((p.X - _downPos.X) / _ppf);
                int newIn = seg.In, newOut = seg.Out;
                if (_drag == DragKind.TrimIn) newIn = Math.Clamp(_origIn + d, 0, _origOut);
                else newOut = Math.Clamp(_origOut + d, _origIn, max);
                if (newIn != seg.In || newOut != seg.Out)
                {
                    StartEdit("Trim segment");
                    seg.In = newIn;
                    seg.Out = newOut;
                    Edited?.Invoke();
                    InvalidateVisual();
                }
                break;
            }

            case DragKind.MovePending:
                if (Math.Abs(p.X - _downPos.X) > 5) _drag = DragKind.Move;
                break;

            case DragKind.Move:
            {
                int ins = InsertionIndexAt(p.X);
                // Inserting right before/after itself is a no-op: hide the marker.
                _insertMarker = ins == _dragIndex || ins == _dragIndex + 1 ? -1 : ins;
                Cursor = Cursors.SizeAll;
                InvalidateVisual();
                break;
            }
        }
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
        if (drag == DragKind.MovePending)
        {
            SeekRequested?.Invoke(FrameAtClamped(p.X));
        }
        else if (drag == DragKind.Move && _insertMarker >= 0)
        {
            int to = _insertMarker > _dragIndex ? _insertMarker - 1 : _insertMarker;
            _insertMarker = -1;
            StartEdit("Move segment");
            Edits.Move(_project, _dragIndex, to);
            SetSelected(to);
            Edited?.Invoke();
        }
        _insertMarker = -1;
        InvalidateVisual();
        if (_editStarted) EditCompleted?.Invoke();
        _editStarted = false;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag != DragKind.None)
        {
            _drag = DragKind.None;
            _insertMarker = -1;
            InvalidateVisual();
            if (_editStarted) EditCompleted?.Invoke();
            _editStarted = false;
        }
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

    private void SetSelected(int idx)
    {
        if (_selected == idx) return;
        _selected = idx;
        InvalidateVisual();
        SelectionChanged?.Invoke(idx);
    }

    // ---- Drop from media bin ----------------------------------------------------------------------

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        if (e.Data.GetDataPresent(MediaDragFormat))
        {
            e.Effects = DragDropEffects.Copy;
            _insertMarker = InsertionIndexAt(e.GetPosition(this).X);
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnDragLeave(DragEventArgs e)
    {
        base.OnDragLeave(e);
        _insertMarker = -1;
        InvalidateVisual();
    }

    protected override void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        _insertMarker = -1;
        InvalidateVisual();
        if (e.Data.GetData(MediaDragFormat) is string id)
        {
            MediaDropped?.Invoke(id, InsertionIndexAt(e.GetPosition(this).X));
            e.Handled = true;
        }
    }
}
