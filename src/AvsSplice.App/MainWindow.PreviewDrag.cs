using System.Windows;
using AvsSplice.App.Controls;
using AvsSplice.Core.Model;
using TextBounds = AvsSplice.App.Preview.TextBoundsMeasurer;

namespace AvsSplice.App;

public partial class MainWindow
{
    private readonly TextBounds _textBounds = new();

    /// <summary>
    /// Supplies the preview with the selected overlay/text's movable box. It is hidden unless
    /// the item is active at the current frame and the timeline preview is showing.
    /// </summary>
    private void RefreshPreviewDragTarget()
    {
        PreviewDragTarget? target = null;
        int frame = Preview.CurrentFrame;

        if (_mode == PreviewMode.Timeline && Preview.Info is { HasVideo: true })
        {
            if (SelectedOverlay is { } overlay && frame >= overlay.Start && frame <= overlay.End)
            {
                var (w, h) = OverlayDisplaySize(overlay);
                target = new PreviewDragTarget(PreviewDragTargetKind.Overlay,
                    new Rect(overlay.X, overlay.Y, w, h), new Point(overlay.X, overlay.Y),
                    ShowAnchor: false, overlay.X, overlay.Y, Resizable: true);
            }
            else if (SelectedText is { Text.Length: > 0 } text && frame >= text.Start && frame <= text.End)
            {
                var anchor = TextBounds.DefaultAnchor(text, _project.Settings.Width, _project.Settings.Height);
                var bounds = _textBounds.Measure(text, _project.Settings.Width, _project.Settings.Height)
                             ?? new Rect(anchor.X, anchor.Y, 0, 0);
                target = new PreviewDragTarget(PreviewDragTargetKind.Text,
                    bounds, anchor, ShowAnchor: true, anchor.X, anchor.Y);
            }
        }

        Preview.SetDragTarget(target);
    }

    /// <summary>The overlay picture's displayed size, matching the generator (native size unless stretched).</summary>
    private (int Width, int Height) OverlayDisplaySize(OverlayItem overlay)
    {
        if (overlay.Kind is OverlayKind.Box or OverlayKind.Blur)
            return (Math.Max(0, overlay.Width ?? 0), Math.Max(0, overlay.Height ?? 0));

        var media = _project.FindMedia(overlay.MediaId);
        int ow = media?.Info?.Width ?? 0, oh = media?.Info?.Height ?? 0;
        int w = overlay.Width is int rw && rw > 0 ? rw : 0;
        int h = overlay.Height is int rh && rh > 0 ? rh : 0;
        if (w == 0 && h == 0) { w = ow; h = oh; }
        else if (w == 0 && ow > 0 && oh > 0) w = Math.Max(1, (int)Math.Round((double)ow * h / oh));
        else if (h == 0 && ow > 0 && oh > 0) h = Math.Max(1, (int)Math.Round((double)oh * w / ow));
        return (Math.Max(0, w), Math.Max(0, h));
    }

    private void OnPreviewDragCompleted(double x, double y)
    {
        if (SelectedOverlay is { } overlay)
        {
            int nx = (int)Math.Round(x), ny = (int)Math.Round(y);
            if (overlay.X == nx && overlay.Y == ny) return;
            Checkpoint("Move overlay");
            overlay.X = nx;
            overlay.Y = ny;
            SetStatus($"Overlay at ({nx}, {ny}).");
            ProjectChanged();
            return;
        }

        if (SelectedText is { } text)
        {
            double nx = Math.Round(x), ny = Math.Round(y);
            if (text.X is double tx && text.Y is double ty &&
                Math.Abs(tx - nx) < 0.001 && Math.Abs(ty - ny) < 0.001)
                return;
            Checkpoint("Move text");
            text.X = nx;
            text.Y = ny;
            SetStatus($"Text at ({nx}, {ny}).");
            ProjectChanged();
        }
    }

    /// <summary>
    /// Handles a resize drag from the preview's grips. Only overlays are resizable (text scales
    /// through its style). The size is written as explicit pixels, even for a media overlay that
    /// was using its native size; resizing back to that size changes nothing.
    /// </summary>
    private void OnPreviewResizeCompleted(double x, double y, double width, double height)
    {
        if (SelectedOverlay is not { } overlay) return;
        int nx = (int)Math.Round(x), ny = (int)Math.Round(y);
        int nw = Math.Max(1, (int)Math.Round(width)), nh = Math.Max(1, (int)Math.Round(height));
        var (cw, ch) = OverlayDisplaySize(overlay);
        if (overlay.X == nx && overlay.Y == ny && cw == nw && ch == nh) return;
        Checkpoint("Resize overlay");
        overlay.X = nx;
        overlay.Y = ny;
        overlay.Width = nw;
        overlay.Height = nh;
        SetStatus($"Overlay {nw}×{nh} at ({nx}, {ny}).");
        ProjectChanged();
    }
}
