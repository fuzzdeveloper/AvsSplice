// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using AvsSplice.App.Preview;
using AvsSplice.FrameServer;

namespace AvsSplice.App.Controls;

public enum PreviewDragTargetKind { Overlay, Text }

/// <summary>
/// A selected timeline item's movable area, in project pixels. <see cref="X"/>/<see cref="Y"/> are the
/// model values the drag starts from (overlay top-left, or text anchor). <see cref="Resizable"/> adds
/// corner/edge grips that change the item's size instead of moving it. An animated overlay adds
/// its motion <see cref="Path"/> (box centres, project pixels) and keyframe <see cref="Nodes"/>.
/// </summary>
public sealed record PreviewDragTarget(
    PreviewDragTargetKind Kind, Rect Bounds, Point Anchor, bool ShowAnchor, double X, double Y,
    bool Resizable = false, IReadOnlyList<Point>? Path = null, IReadOnlyList<PreviewKeyframeNode>? Nodes = null);

/// <summary>A keyframe dot at an overlay centre or text anchor. CanSeek is false at the item's
/// current position so a left-click there starts a move; right-click deletion remains available.</summary>
public sealed record PreviewKeyframeNode(int Frame, Point Position, bool Current, bool CanSeek = true);

/// <summary>A copy of the frame currently presented in the preview (top-down BGRA).</summary>
internal sealed record PresentedFrameData(int Frame, int Width, int Height, byte[] Bgra);

/// <summary>Video preview + transport bound to a <see cref="PreviewEngine"/> (one host process).</summary>
public partial class PreviewPanel : UserControl
{
    private readonly PreviewEngine _engine = new();
    private ScriptInfo? _info;
    private WriteableBitmap? _bitmap;
    private int _currentFrame;
    private bool _suppressScrub;
    private bool _muted;
    private int _openSequence;
    private int? _markIn, _markOut;
    /// <summary>Stopwatch from OpenAsync until the first frame is on screen (profiling only).</summary>
    private System.Diagnostics.Stopwatch? _profileFirstFrame;
    private DoubleAnimation? _vsyncAnimation;

    private PreviewDragTarget? _dragTarget;
    private bool _dragging;
    private PreviewDragTarget? _dragStartTarget;
    private Point _dragMouseStart;
    private double _dragX, _dragY;
    private Rect _dragBounds;
    private Point _dragAnchor;
    private PreviewResizeHandle _resizeHandle = PreviewResizeHandle.None;
    private double _dragW, _dragH;
    private double? _snapGuideX, _snapGuideY;

    private static readonly Brush DragStroke = new SolidColorBrush(Color.FromRgb(0x4E, 0xA1, 0xFF));
    private static readonly Brush DragFill = new SolidColorBrush(Color.FromArgb(0x28, 0x4E, 0xA1, 0xFF));
    private static readonly Brush AnchorStroke = new SolidColorBrush(Color.FromRgb(0xFF, 0xC1, 0x07));
    private static readonly Brush AnchorFill = new SolidColorBrush(Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF));
    private static readonly Brush PathStroke = new SolidColorBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF));
    private static readonly Brush PathShadow = new SolidColorBrush(Color.FromArgb(0x90, 0x00, 0x00, 0x00));
    private static readonly Brush NodeFill = new SolidColorBrush(Color.FromRgb(0x4E, 0xA1, 0xFF));
    private static readonly Brush SnapGuideStroke = new SolidColorBrush(Color.FromArgb(0xC0, 0x4F, 0xC3, 0xF7));

    public PreviewPanel()
    {
        InitializeComponent();
        CompositionTarget.Rendering += OnRendering;
        PreviewImage.SizeChanged += (_, _) => DrawSelection();
        UpdateTransport();
        UpdateMuteButton();
    }

    /// <summary>Raised whenever the displayed/current frame changes (seek or playback).</summary>
    public event Action<int>? FrameChanged;
    /// <summary>Raised when the volume slider moves (not when mute toggles).</summary>
    public event Action<double>? VolumeChanged;
    /// <summary>Raised when a selection drag ends (new model X/Y in project pixels).</summary>
    public event Action<double, double>? DragCompleted;
    /// <summary>Raised when a resize drag ends (new model X/Y, width/height in project pixels).</summary>
    public event Action<double, double, double, double>? ResizeCompleted;
    /// <summary>A keyframe dot was clicked (its timeline frame): the host seeks there.</summary>
    public event Action<int>? KeyframeNodeClicked;
    /// <summary>A keyframe dot was right-clicked (its timeline frame): the host deletes it.</summary>
    public event Action<int>? KeyframeNodeDeleteRequested;
    /// <summary>
    /// The transport finished with the keyboard (Enter/Escape in the frame box) and the host
    /// should take focus back, so window shortcuts keep working.
    /// </summary>
    public event Action? FocusReleaseRequested;

    public ScriptInfo? Info => _info;
    public int CurrentFrame => _currentFrame;
    public bool IsPlaying => _engine.IsPlaying;

    /// <summary>Copies the last frame presented in the picture area, without decoding or moving anything.</summary>
    internal bool TryCapturePresentedFrame(out PresentedFrameData frame)
    {
        frame = null!;
        if (_info is not { HasVideo: true } info || _bitmap == null ||
            ErrorPanel.Visibility == Visibility.Visible || Placeholder.Visibility == Visibility.Visible)
            return false;
        int w = _bitmap.PixelWidth, h = _bitmap.PixelHeight;
        if (w <= 0 || h <= 0 || w != info.Width || h != info.Height) return false;
        var data = new byte[w * 4 * h];
        _bitmap.CopyPixels(data, w * 4, 0);
        frame = new PresentedFrameData(_currentFrame, w, h, data);
        return true;
    }

    /// <summary>Raised when the preview speed actually changes (keyboard or menu).</summary>
    public event Action<float>? PlaybackRateChanged;

    /// <summary>Current preview speed multiplier (1 = normal, audio plays only at 1×).</summary>
    public float PlaybackRate => _engine.PlaybackRate;

    public PreviewMatrix Matrix { get => _engine.Matrix; set => _engine.Matrix = value; }

    public double Volume
    {
        get => VolumeSlider.Value;
        set
        {
            VolumeSlider.Value = value;
            ApplyVolume();
        }
    }

    /// <summary>
    /// Silences preview audio without touching <see cref="Volume"/>; unmuting restores that level.
    /// </summary>
    public bool Muted
    {
        get => _muted;
        set
        {
            if (_muted == value) return;
            _muted = value;
            UpdateMuteButton();
            ApplyVolume();
        }
    }

    private void ApplyVolume() => _engine.Volume = (float)(_muted ? 0 : VolumeSlider.Value);

    private void UpdateMuteButton()
    {
        MuteButton.Content = _muted ? "🔇" : "🔊";
        MuteButton.ToolTip = _muted ? "Unmute" : "Mute";
    }

    /// <summary>Text of the overlay in the picture's top-left corner ("Timeline", "Source: …").
    /// A preview speed other than 1× is appended to it; see <see cref="UpdateBadge"/>.</summary>
    public string Badge
    {
        get => _badge;
        set
        {
            _badge = value;
            UpdateBadge();
        }
    }

    private string _badge = "";

    private void UpdateBadge()
    {
        float rate = _engine.PlaybackRate;
        bool sped = Math.Abs(rate - 1f) > 0.0001f;
        string text = sped && _badge.Length > 0 ? _badge + "  Rate: " + FormatRate(rate) + "×" : _badge;
        ModeBadge.Text = text;
        ModeBadge.ToolTip = sped
            ? "Preview speed is not 1×, so audio is off (Ctrl+Down / Ctrl+Up to change it, Ctrl+R for 1×)."
            : null;
        ModeBadge.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static string FormatRate(float rate) =>
        rate.ToString("G", System.Globalization.CultureInfo.InvariantCulture);

    public bool ZoomFit
    {
        get => PreviewImage.Stretch == Stretch.Uniform;
        set
        {
            PreviewImage.Stretch = value ? Stretch.Uniform : Stretch.None;
            var vis = value ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            Scroller.HorizontalScrollBarVisibility = vis;
            Scroller.VerticalScrollBarVisibility = vis;
            DrawSelection();
        }
    }

    /// <summary>Sets the selected item's movable area, or null to hide it.</summary>
    public void SetDragTarget(PreviewDragTarget? target)
    {
        if (Equals(_dragTarget, target)) return;
        _dragTarget = target;
        if (!_dragging) DrawSelection();
    }

    // ---- Opening ----------------------------------------------------------------

    /// <summary>Opens a script. Returns null on success, otherwise the error message (also shown in the panel).</summary>
    public async Task<string?> OpenAsync(string path, int keepFrame, string busyText, bool clearPrevious = false, string? pictureNote = null, string? workingDir = null)
    {
        int seq = ++_openSequence;
        var profile = Profile.Start();
        _profileFirstFrame = null;
        if (clearPrevious)
        {
            _info = null;
            PreviewImage.Source = null;
            _bitmap = null;
            UpdateTransport();
            UpdateMarks();
        }
        ShowBusy(busyText);
        HideError();
        Placeholder.Visibility = Visibility.Collapsed;
        try
        {
            var info = await _engine.OpenAsync(path, workingDir);
            if (seq != _openSequence) return null; // superseded
            _info = info;
            DrawSelection();
            if (!info.HasVideo)
            {
                PreviewImage.Source = null;
                ShowError("This script has no video.");
            }
            else if (pictureNote != null)
            {
                Placeholder.Text = pictureNote;
                Placeholder.Visibility = Visibility.Visible;
            }
            var sinceOpen = profile;
            _suppressScrub = true;
            Scrubber.Maximum = Math.Max(0, info.FrameCount - 1);
            _suppressScrub = false;
            UpdateMarks();
            Seek(keepFrame >= 0 ? Math.Min(keepFrame, Math.Max(0, info.FrameCount - 1)) : 0);
            if (info.HasVideo && pictureNote == null) _profileFirstFrame = sinceOpen;
            return null;
        }
        catch (Exception ex)
        {
            if (seq != _openSequence) return null;
            _info = null;
            _profileFirstFrame = null;
            PreviewImage.Source = null;
            _bitmap = null;
            UpdateTransport();
            string msg = ex is HostCrashedException ? ex.Message : "Script error:\n\n" + ex.Message;
            ShowError(msg);
            return msg;
        }
        finally
        {
            if (seq == _openSequence) HideBusy();
        }
    }

    /// <summary>Clears the picture and shows a message instead.</summary>
    public void ShowPlaceholder(string text)
    {
        ++_openSequence;
        _engine.Close();
        _info = null;
        _profileFirstFrame = null;
        PreviewImage.Source = null;
        _bitmap = null;
        DrawSelection();
        HideError();
        HideBusy();
        Placeholder.Text = text;
        Placeholder.Visibility = Visibility.Visible;
        UpdateTransport();
    }

    public void Shutdown()
    {
        CompositionTarget.Rendering -= OnRendering;
        StopDummyAnimation();
        _engine.Dispose();
    }

    // ---- In/out marks ---------------------------------------------------------------

    public void SetMarks(int? markIn, int? markOut)
    {
        _markIn = markIn;
        _markOut = markOut;
        UpdateMarks();
    }

    private void UpdateMarks()
    {
        if (_info == null || (_markIn == null && _markOut == null) || Scrubber.ActualWidth <= 0)
        {
            MarkRect.Visibility = Visibility.Collapsed;
            return;
        }
        int last = Math.Max(1, _info.FrameCount - 1);
        int a = Math.Clamp(_markIn ?? 0, 0, last), b = Math.Clamp(_markOut ?? last, 0, last);
        if (b < a) (a, b) = (b, a);
        // The slider thumb travels across the width minus the thumb (~11 px).
        const double thumb = 11;
        double w = Scrubber.ActualWidth - thumb;
        double x0 = thumb / 2 + w * a / last, x1 = thumb / 2 + w * b / last;
        Canvas.SetLeft(MarkRect, x0);
        Canvas.SetTop(MarkRect, Scrubber.ActualHeight / 2 - 3);
        MarkRect.Width = Math.Max(2, x1 - x0);
        MarkRect.Visibility = Visibility.Visible;
    }

    private void OnScrubberSizeChanged(object sender, SizeChangedEventArgs e) => UpdateMarks();

    // ---- Navigation -------------------------------------------------------------------

    public void Seek(int frame)
    {
        if (_info == null) return;
        bool wasPlaying = _engine.IsPlaying;
        if (wasPlaying) _engine.Stop();
        _currentFrame = Math.Clamp(frame, 0, Math.Max(0, _info.FrameCount - 1));
        _engine.RequestFrame(_currentFrame);
        UpdateTransport();
        FrameChanged?.Invoke(_currentFrame);
        if (wasPlaying) { _engine.Play(_currentFrame); StartDummyAnimation(); }
    }

    public void Step(int delta) => Seek(_currentFrame + delta);

    /// <summary>
    /// Changes the preview speed. Playback is restarted at the frame on screen so the new rate
    /// is anchored there (and so audio starts/stops as it crosses 1×); paused playback just
    /// takes the rate for the next play.
    /// </summary>
    public void SetPlaybackRate(float rate)
    {
        rate = Math.Clamp(rate, PreviewEngine.MinPlaybackRate, PreviewEngine.MaxPlaybackRate);
        if (Math.Abs(rate - _engine.PlaybackRate) < 0.0001f) return;
        bool wasPlaying = _engine.IsPlaying;
        int at = Math.Clamp(_currentFrame, 0, Math.Max(0, (_info?.FrameCount ?? 1) - 2));
        if (wasPlaying) _engine.Stop();
        _engine.PlaybackRate = rate;
        UpdateBadge();
        PlaybackRateChanged?.Invoke(_engine.PlaybackRate);
        if (wasPlaying) { _engine.Play(at); StartDummyAnimation(); }
        UpdateTransport();
    }

    public void Stop()
    {
        if (!_engine.IsPlaying) return;
        _engine.Stop();
        _engine.RequestFrame(_currentFrame);
        StopDummyAnimation();
        UpdateTransport();
    }

    public void TogglePlay()
    {
        if (_info == null) return;
        if (_engine.IsPlaying)
        {
            Stop();
        }
        else
        {
            if (_currentFrame >= _info.FrameCount - 1) _currentFrame = 0;
            ApplyVolume();
            _engine.Play(_currentFrame);
            StartDummyAnimation();
        }
        UpdateTransport();
    }

    private int FramesForSeconds(double s) => _info == null ? 0 : Math.Max(1, (int)Math.Round(s * _info.Fps));

    /// <summary>Handles transport keys. Returns true if handled.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        if (FrameBox.IsKeyboardFocused) return false;
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.Space: TogglePlay(); return true;
            case Key.Left: Step(ctrl ? -FramesForSeconds(10) : shift ? -FramesForSeconds(1) : -1); return true;
            case Key.Right: Step(ctrl ? FramesForSeconds(10) : shift ? FramesForSeconds(1) : 1); return true;
            case Key.Home: Seek(0); return true;
            case Key.End: Seek(int.MaxValue); return true;
            case Key.Up when ctrl: SetPlaybackRate(_engine.PlaybackRate * 2); return true;
            case Key.Down when ctrl: SetPlaybackRate(_engine.PlaybackRate / 2); return true;
            case Key.R when ctrl: SetPlaybackRate(1f); return true;
            case Key.J when ctrl:
                FrameBox.Focus();
                FrameBox.SelectAll();
                return true;
        }
        return false;
    }

    // ---- Render loop ---------------------------------------------------------------------

    /// <summary>
    /// Keeps WPF compositing every vsync while playback runs. A Rendering subscriber alone does
    /// not: WPF renders frames on demand, so between 24 fps bitmap updates the callback drifts
    /// to ~30–45 Hz, frames are held for irregular numbers of refreshes and some are never
    /// presented. The animated (invisible) 1 px shift gives the composition a reason to render
    /// every frame, making Rendering tick at the display rate.
    /// </summary>
    private void StartDummyAnimation()
    {
        if (_vsyncAnimation != null) return;
        var animation = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(500))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            AutoReverse = true,
        };
        DummyAnimationRectangleTransform.BeginAnimation(TranslateTransform.XProperty, animation);
        _vsyncAnimation = animation;
    }

    private void StopDummyAnimation()
    {
        if (_vsyncAnimation == null) return;
        DummyAnimationRectangleTransform.BeginAnimation(TranslateTransform.XProperty, null);
        _vsyncAnimation = null;
    }

    private void SyncDummyAnimation()
    {
        if (_engine.IsPlaying) StartDummyAnimation();
        else StopDummyAnimation();
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var fatal = _engine.TakeFatalError();
        if (fatal != null && _info != null) ShowError(fatal);

        var frame = _engine.TakeFrameToShow(out bool ended);
        if (frame != null)
        {
            try { Present(frame); }
            finally { _engine.Presented(frame); }
        }

        if (ended)
        {
            _engine.Stop();
            StopDummyAnimation();
            if (_info != null) _currentFrame = _info.FrameCount - 1;
            // Keep the last frame on screen (otherwise the idle worker re-serves an older request).
            _engine.RequestFrame(_currentFrame);
            UpdateTransport();
            FrameChanged?.Invoke(_currentFrame);
        }

        if (!_engine.IsPlaying && _info != null)
        {
            var err = _engine.FrameError;
            if (err != null) ShowError($"Error at frame {_currentFrame}:\n\n{err}");
            else if (ErrorPanel.Visibility == Visibility.Visible && ErrorText.Text.StartsWith("Error at frame")) HideError();
        }

        SyncDummyAnimation();
        if (_engine.IsPlaying != (PlayButton.Content as string == "⏸")) UpdateTransport();
    }

    private void Present(FrameBuffer frame)
    {
        if (_info == null) return;
        // A frame decoded for a script that has just been replaced can still arrive while _info
        // is the previous script's. Showing it would read past the buffer (size mismatch).
        if (frame.Data.Length < _info.FrameBytes) return;
        if (_bitmap == null || _bitmap.PixelWidth != _info.Width || _bitmap.PixelHeight != _info.Height)
        {
            _bitmap = new WriteableBitmap(_info.Width, _info.Height, 96, 96, PixelFormats.Bgr32, null);
        }
        if (PreviewImage.Source != _bitmap) PreviewImage.Source = _bitmap;
        _bitmap.WritePixels(new Int32Rect(0, 0, _info.Width, _info.Height), frame.Data, _info.FrameStride, 0);

        // Time from "open" to the first uploaded frame: what the user actually waits for.
        if (_profileFirstFrame is { } opened)
        {
            _profileFirstFrame = null;
            Profile.Write($"first frame badge=\"{_badge}\" frame={frame.Frame}", ("since open", Profile.Mark(opened)));
        }

        if (_engine.IsPlaying && frame.Frame != _currentFrame)
        {
            _currentFrame = frame.Frame;
            UpdateTransport();
            FrameChanged?.Invoke(_currentFrame);
        }
    }

    // ---- Selection drag target --------------------------------------------------------------

    private void DrawSelection()
    {
        SelectionCanvas.Children.Clear();
        SelectionCanvas.Cursor = Cursors.Arrow;
        if (_info is not { HasVideo: true } || _info.Width <= 0 || _info.Height <= 0)
        {
            SelectionCanvas.Clip = null;
            return;
        }

        var (scale, ox, oy, content) = ViewTransform();
        if (content.IsEmpty)
        {
            SelectionCanvas.Clip = null;
            return;
        }
        // Never paint the box over the letterbox/black surround.
        SelectionCanvas.Clip = new RectangleGeometry(content);
        DrawSnapGuides(ox, oy, scale, content);

        var target = _dragging ? _dragStartTarget : _dragTarget;
        if (target == null) return;

        DrawMotionPath(target, ox, oy, scale);

        Rect bounds = _dragging ? _dragBounds : target.Bounds;
        Point anchor = _dragging ? _dragAnchor : target.Anchor;
        if (bounds.Width > 0 && bounds.Height > 0)
        {
            var rect = new Rectangle
            {
                Width = Math.Max(1, bounds.Width * scale),
                Height = Math.Max(1, bounds.Height * scale),
                Stroke = DragStroke,
                StrokeThickness = 1.5,
                Fill = DragFill,
                IsHitTestVisible = false,
            };
            if (target.Kind == PreviewDragTargetKind.Text)
                rect.StrokeDashArray = new DoubleCollection { 4, 3 };
            Canvas.SetLeft(rect, ox + bounds.X * scale);
            Canvas.SetTop(rect, oy + bounds.Y * scale);
            SelectionCanvas.Children.Add(rect);

            if (target.Resizable) DrawResizeHandles(ox, oy, scale, bounds);
        }

        if (target.ShowAnchor)
        {
            double ax = ox + anchor.X * scale, ay = oy + anchor.Y * scale;
            const double arm = 7;
            foreach (var line in new[]
            {
                new Line { X1 = ax - arm, Y1 = ay, X2 = ax + arm, Y2 = ay },
                new Line { X1 = ax, Y1 = ay - arm, X2 = ax, Y2 = ay + arm },
            })
            {
                line.Stroke = AnchorStroke;
                line.StrokeThickness = 1.5;
                line.IsHitTestVisible = false;
                SelectionCanvas.Children.Add(line);
            }
            var dot = new Ellipse
            {
                Width = 9, Height = 9, Fill = AnchorFill, Stroke = AnchorStroke,
                StrokeThickness = 1.5, IsHitTestVisible = false,
            };
            Canvas.SetLeft(dot, ax - 4.5);
            Canvas.SetTop(dot, ay - 4.5);
            SelectionCanvas.Children.Add(dot);
        }

        if (_dragging)
            SelectionCanvas.Cursor = _resizeHandle != PreviewResizeHandle.None
                ? CursorForHandle(_resizeHandle) : Cursors.SizeAll;
    }

    /// <summary>Frame edge/centre lines the current Ctrl-drag is snapped to.</summary>
    private void DrawSnapGuides(double ox, double oy, double scale, Rect content)
    {
        if (!_dragging) return;
        if (_snapGuideX is double guideX)
        {
            double x = ox + guideX * scale;
            SelectionCanvas.Children.Add(new Line
            {
                X1 = x, Y1 = content.Top, X2 = x, Y2 = content.Bottom,
                Stroke = SnapGuideStroke, StrokeThickness = 1, IsHitTestVisible = false,
            });
        }
        if (_snapGuideY is double guideY)
        {
            double y = oy + guideY * scale;
            SelectionCanvas.Children.Add(new Line
            {
                X1 = content.Left, Y1 = y, X2 = content.Right, Y2 = y,
                Stroke = SnapGuideStroke, StrokeThickness = 1, IsHitTestVisible = false,
            });
        }
    }

    /// <summary>
    /// The dotted motion path (a dark copy underneath keeps it visible on light pictures) and the
    /// keyframe dots, the one at the playhead filled. Drawn under the box.
    /// </summary>
    private void DrawMotionPath(PreviewDragTarget target, double ox, double oy, double scale)
    {
        if (target.Path is { Count: > 1 } path)
        {
            var points = new PointCollection(path.Select(p => new Point(ox + p.X * scale, oy + p.Y * scale)));
            SelectionCanvas.Children.Add(new Polyline { Points = points, Stroke = PathShadow, StrokeThickness = 3, IsHitTestVisible = false });
            SelectionCanvas.Children.Add(new Polyline
            {
                Points = points, Stroke = PathStroke, StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 2, 2 }, IsHitTestVisible = false,
            });
        }
        foreach (var node in target.Nodes ?? [])
        {
            const double r = 5;
            var dot = new Rectangle
            {
                Width = r * 2, Height = r * 2,
                Fill = node.Current ? NodeFill : AnchorFill, Stroke = node.Current ? AnchorFill : NodeFill,
                StrokeThickness = 1.5, IsHitTestVisible = false,
                RenderTransform = new RotateTransform(45, r, r),
            };
            Canvas.SetLeft(dot, ox + node.Position.X * scale - r);
            Canvas.SetTop(dot, oy + node.Position.Y * scale - r);
            SelectionCanvas.Children.Add(dot);
        }
    }

    /// <summary>The keyframe dot under a canvas point (screen pixels, so it is easy to hit at any zoom).</summary>
    private PreviewKeyframeNode? HitKeyframeNode(Point canvasPoint, bool forSeek = true)
    {
        if (_dragging || _dragTarget?.Nodes is not { Count: > 0 } nodes) return null;
        var (scale, ox, oy, _) = ViewTransform();
        return FindKeyframeNode(nodes, canvasPoint, scale, ox, oy, forSeek);
    }

    /// <summary>Screen-space node hit testing, shared by seeking/hover and right-click deletion.</summary>
    internal static PreviewKeyframeNode? FindKeyframeNode(IReadOnlyList<PreviewKeyframeNode> nodes,
        Point canvasPoint, double scale, double ox, double oy, bool forSeek)
    {
        if (!(scale > 0)) scale = 1;
        const double slack = 8;
        PreviewKeyframeNode? best = null;
        double bestD = slack * slack;
        foreach (var n in nodes)
        {
            if (forSeek && !n.CanSeek) continue;
            double dx = canvasPoint.X - (ox + n.Position.X * scale), dy = canvasPoint.Y - (oy + n.Position.Y * scale);
            double d = dx * dx + dy * dy;
            if (d <= bestD) { best = n; bestD = d; }
        }
        return best;
    }

    private void OnSelectionRightMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (HitKeyframeNode(e.GetPosition(SelectionCanvas), forSeek: false) is not { } node) return;
        KeyframeNodeDeleteRequested?.Invoke(node.Frame);
        e.Handled = true;
    }

    /// <summary>Grips are 8 px on screen whatever the zoom, so they stay grabbable in fit view.</summary>
    private void DrawResizeHandles(double offsetX, double offsetY, double scale, Rect bounds)
    {
        const double half = 4;
        foreach (var handle in PreviewResize.Handles)
        {
            var p = PreviewResize.HandlePoint(bounds, handle);
            var grip = new Rectangle
            {
                Width = half * 2,
                Height = half * 2,
                Fill = AnchorFill,
                Stroke = DragStroke,
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(grip, offsetX + p.X * scale - half);
            Canvas.SetTop(grip, offsetY + p.Y * scale - half);
            SelectionCanvas.Children.Add(grip);
        }
    }

    private static Cursor CursorForHandle(PreviewResizeHandle handle) => handle switch
    {
        PreviewResizeHandle.NorthWest or PreviewResizeHandle.SouthEast => Cursors.SizeNWSE,
        PreviewResizeHandle.NorthEast or PreviewResizeHandle.SouthWest => Cursors.SizeNESW,
        PreviewResizeHandle.North or PreviewResizeHandle.South => Cursors.SizeNS,
        PreviewResizeHandle.East or PreviewResizeHandle.West => Cursors.SizeWE,
        _ => Cursors.Arrow,
    };

    /// <summary>Grip hit test in canvas (screen) pixels, so the grab area does not shrink with zoom.</summary>
    private PreviewResizeHandle HitResizeHandle(Point canvasPoint)
    {
        var target = _dragging ? _dragStartTarget : _dragTarget;
        if (target is not { Resizable: true }) return PreviewResizeHandle.None;
        Rect bounds = _dragging ? _dragBounds : target.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return PreviewResizeHandle.None;
        var (scale, ox, oy, _) = ViewTransform();
        if (!(scale > 0)) scale = 1;
        const double slack = 6;
        foreach (var handle in PreviewResize.Handles)
        {
            var p = PreviewResize.HandlePoint(bounds, handle);
            if (Math.Abs(canvasPoint.X - (ox + p.X * scale)) <= slack &&
                Math.Abs(canvasPoint.Y - (oy + p.Y * scale)) <= slack)
                return handle;
        }
        return PreviewResizeHandle.None;
    }

    private (double Scale, double OffsetX, double OffsetY, Rect Content) ViewTransform()
    {
        if (_info is not { HasVideo: true } info || info.Width <= 0 || info.Height <= 0)
            return (1, 0, 0, Rect.Empty);
        double iw = PreviewImage.ActualWidth, ih = PreviewImage.ActualHeight;
        if (iw <= 0 || ih <= 0) return (1, 0, 0, Rect.Empty);

        double scale = ZoomFit ? Math.Min(iw / info.Width, ih / info.Height) : 1.0;
        if (!(scale > 0) || double.IsInfinity(scale)) scale = 1;
        double cw = info.Width * scale, ch = info.Height * scale;
        double ox = (iw - cw) / 2, oy = (ih - ch) / 2;
        return (scale, ox, oy, new Rect(ox, oy, cw, ch));
    }

    private Point ToProject(Point canvasPoint)
    {
        var (scale, ox, oy, _) = ViewTransform();
        return new Point((canvasPoint.X - ox) / scale, (canvasPoint.Y - oy) / scale);
    }

    private bool HitDragTarget(Point projectPoint)
    {
        var target = _dragging ? _dragStartTarget : _dragTarget;
        if (target == null) return false;
        var (scale, _, _, _) = ViewTransform();
        if (!(scale > 0)) scale = 1;
        double pad = 4 / scale;
        Rect b = target.Bounds;
        if ((b.Width > 0 || b.Height > 0) &&
            new Rect(b.X - pad, b.Y - pad, b.Width + 2 * pad, b.Height + 2 * pad).Contains(projectPoint))
            return true;
        if (!target.ShowAnchor) return false;
        double r = 10 / scale;
        double dx = projectPoint.X - target.Anchor.X, dy = projectPoint.Y - target.Anchor.Y;
        return dx * dx + dy * dy <= r * r;
    }

    private void OnSelectionCanvasSizeChanged(object sender, SizeChangedEventArgs e) => DrawSelection();

    private void OnSelectionMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_dragTarget is not { } target || _info == null) return;
        var canvasPoint = e.GetPosition(SelectionCanvas);
        // Grips win. Only nodes away from the item's current position can steal a move click.
        if (HitResizeHandle(canvasPoint) == PreviewResizeHandle.None && HitKeyframeNode(canvasPoint) is { } node)
        {
            KeyframeNodeClicked?.Invoke(node.Frame);
            e.Handled = true;
            return;
        }
        var point = ToProject(canvasPoint);
        var handle = HitResizeHandle(canvasPoint);
        if (handle == PreviewResizeHandle.None && !HitDragTarget(point)) return;

        _dragStartTarget = target;
        _dragMouseStart = point;
        _dragX = target.X;
        _dragY = target.Y;
        _dragBounds = target.Bounds;
        _dragAnchor = target.Anchor;
        _dragW = target.Bounds.Width;
        _dragH = target.Bounds.Height;
        _resizeHandle = handle;
        _dragging = true;
        _snapGuideX = _snapGuideY = null;
        if (!SelectionCanvas.CaptureMouse())
        {
            _dragging = false;
            _dragStartTarget = null;
            return;
        }
        SelectionCanvas.Focus();
        DrawSelection();
        e.Handled = true;
    }

    private void OnSelectionMouseMove(object sender, MouseEventArgs e)
    {
        var canvasPoint = e.GetPosition(SelectionCanvas);
        if (!_dragging)
        {
            var hover = HitResizeHandle(canvasPoint);
            SelectionCanvas.Cursor = hover != PreviewResizeHandle.None
                ? CursorForHandle(hover)
                : HitKeyframeNode(canvasPoint) != null ? Cursors.Hand
                : HitDragTarget(ToProject(canvasPoint)) ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }
        if (_dragStartTarget == null) return;

        var point = ToProject(canvasPoint);
        if (_resizeHandle != PreviewResizeHandle.None)
        {
            ResizeTo(point);
            e.Handled = true;
            return;
        }
        double dx = point.X - _dragMouseStart.X, dy = point.Y - _dragMouseStart.Y;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        double nx = _dragStartTarget.X + dx;
        double ny = _dragStartTarget.Y + dy;
        double? oldGuideX = _snapGuideX, oldGuideY = _snapGuideY;
        _snapGuideX = _snapGuideY = null;
        if (ctrl && _info is { } info)
        {
            var (scale, _, _, _) = ViewTransform();
            if (!(scale > 0)) scale = 1;
            var bounds = new Rect(_dragStartTarget.Bounds.X + dx, _dragStartTarget.Bounds.Y + dy,
                _dragStartTarget.Bounds.Width, _dragStartTarget.Bounds.Height);
            var snap = PreviewSnap.SnapMove(bounds, nx, ny, _dragStartTarget.X, _dragStartTarget.Y,
                info.Width, info.Height, PreviewSnap.Pixels / scale);
            nx += snap.Dx;
            ny += snap.Dy;
            _snapGuideX = snap.GuideX;
            _snapGuideY = snap.GuideY;
        }

        nx = Math.Round(nx);
        ny = Math.Round(ny);
        if (Math.Abs(nx - _dragX) < 0.001 && Math.Abs(ny - _dragY) < 0.001)
        {
            // The box may not have moved while the guide it is snapped to did.
            if (_snapGuideX != oldGuideX || _snapGuideY != oldGuideY) DrawSelection();
            return;
        }

        _dragX = nx;
        _dragY = ny;
        double ox = nx - _dragStartTarget.X, oy = ny - _dragStartTarget.Y;
        _dragBounds = new Rect(_dragStartTarget.Bounds.X + ox, _dragStartTarget.Bounds.Y + oy,
            _dragStartTarget.Bounds.Width, _dragStartTarget.Bounds.Height);
        _dragAnchor = new Point(_dragStartTarget.Anchor.X + ox, _dragStartTarget.Anchor.Y + oy);
        DrawSelection();
        e.Handled = true;
    }

    /// <summary>
    /// Resizes the target from its start rect to the pointer, keeping the opposite edge/corner
    /// fixed. Corner grips keep the starting aspect ratio unless Shift is held (Shift frees it).
    /// Model sizes are whole pixels.
    /// </summary>
    private void ResizeTo(Point point)
    {
        if (_dragStartTarget is not { } start) return;
        var resized = PreviewResize.Resize(start.Bounds, _resizeHandle, point,
            !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        if (resized.X == _dragX && resized.Y == _dragY &&
            resized.Width == _dragW && resized.Height == _dragH) return;

        _dragX = resized.X;
        _dragY = resized.Y;
        _dragW = resized.Width;
        _dragH = resized.Height;
        _dragBounds = resized;
        _dragAnchor = new Point(resized.X, resized.Y);
        DrawSelection();
    }

    private void OnSelectionMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _snapGuideX = _snapGuideY = null;
        SelectionCanvas.ReleaseMouseCapture();
        SelectionCanvas.Cursor = Cursors.Arrow;
        var start = _dragStartTarget;
        var handle = _resizeHandle;
        _resizeHandle = PreviewResizeHandle.None;
        _dragStartTarget = null;
        if (start != null)
        {
            if (handle != PreviewResizeHandle.None)
            {
                if (Math.Abs(_dragW - start.Bounds.Width) > 0.001 || Math.Abs(_dragH - start.Bounds.Height) > 0.001 ||
                    Math.Abs(_dragX - start.X) > 0.001 || Math.Abs(_dragY - start.Y) > 0.001)
                    ResizeCompleted?.Invoke(_dragX, _dragY, _dragW, _dragH);
            }
            else if (Math.Abs(_dragX - start.X) > 0.001 || Math.Abs(_dragY - start.Y) > 0.001)
            {
                DragCompleted?.Invoke(_dragX, _dragY);
            }
        }
        DrawSelection();
        e.Handled = true;
    }

    private void OnSelectionLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _snapGuideX = _snapGuideY = null;
        _dragStartTarget = null;
        _resizeHandle = PreviewResizeHandle.None;
        DrawSelection();
    }

    private void OnSelectionKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || !_dragging) return;
        _dragging = false;
        _snapGuideX = _snapGuideY = null;
        _dragStartTarget = null;
        _resizeHandle = PreviewResizeHandle.None;
        SelectionCanvas.ReleaseMouseCapture();
        DrawSelection();
        e.Handled = true;
    }

    private void OnSelectionMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_dragging) SelectionCanvas.Cursor = Cursors.Arrow;
    }

    // ---- UI state ---------------------------------------------------------------------------

    private void UpdateTransport()
    {
        PlayButton.Content = _engine.IsPlaying ? "⏸" : "▶";
        if (_info == null)
        {
            FrameCountText.Text = "";
            TimecodeText.Text = "";
            if (!FrameBox.IsKeyboardFocused) FrameBox.Text = "";
            _suppressScrub = true;
            Scrubber.Maximum = 0;
            _suppressScrub = false;
            MarkRect.Visibility = Visibility.Collapsed;
            return;
        }
        _suppressScrub = true;
        Scrubber.Value = _currentFrame;
        _suppressScrub = false;
        if (!FrameBox.IsKeyboardFocused) FrameBox.Text = _currentFrame.ToString();
        FrameCountText.Text = $"/ {_info.FrameCount - 1}";
        TimecodeText.Text = $"{FormatTime(_currentFrame)} / {FormatTime(_info.FrameCount)}";
    }

    public string FormatTime(int frame)
    {
        if (_info == null || _info.FpsNumerator == 0) return "";
        return Timecode.Format((double)frame * _info.FpsDenominator / _info.FpsNumerator);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void HideError() => ErrorPanel.Visibility = Visibility.Collapsed;

    private void ShowBusy(string text)
    {
        BusyText.Text = text;
        BusyPanel.Visibility = Visibility.Visible;
    }

    private void HideBusy() => BusyPanel.Visibility = Visibility.Collapsed;

    // ---- Event handlers ------------------------------------------------------------------------

    private void OnFirst(object sender, RoutedEventArgs e) => Seek(0);
    private void OnLast(object sender, RoutedEventArgs e) => Seek(int.MaxValue);
    private void OnPrev(object sender, RoutedEventArgs e) => Step(-1);
    private void OnNext(object sender, RoutedEventArgs e) => Step(1);
    private void OnPlayPause(object sender, RoutedEventArgs e) => TogglePlay();

    private void OnScrubberChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressScrub) return;
        Seek((int)Math.Round(e.NewValue));
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        ApplyVolume();
        VolumeChanged?.Invoke(e.NewValue);
    }

    private void OnMuteClick(object sender, RoutedEventArgs e) => Muted = !Muted;

    private void OnFrameBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (int.TryParse(FrameBox.Text.Trim(), out int n)) Seek(n);
            FocusReleaseRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            FocusReleaseRequested?.Invoke();
            UpdateTransport();
            e.Handled = true;
        }
    }
}

public static class Timecode
{
    public static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.fff") : t.ToString(@"mm\:ss\.fff");
    }
}
