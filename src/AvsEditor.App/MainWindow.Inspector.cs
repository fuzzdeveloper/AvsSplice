using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AvsEditor.App.Controls;
using AvsEditor.Core.Model;

namespace AvsEditor.App;

public partial class MainWindow
{
    private bool _refreshingInspector;

    private Segment? SelectedSegment =>
        Timeline.SelectedIndex >= 0 && Timeline.SelectedIndex < _project.Timeline.Main.Count
            ? _project.Timeline.Main[Timeline.SelectedIndex] : null;

    private void HookInspector()
    {
        foreach (var box in new[] { SegIn, SegOut, SegLabel, TransFrames, TransColor, FadeInBox, FadeOutBox, FadeColorBox })
        {
            box.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) { CommitInspector((TextBox)s!); e.Handled = true; }
                else if (e.Key == Key.Escape) { RefreshInspector(); Keyboard.ClearFocus(); e.Handled = true; }
            };
            box.LostKeyboardFocus += (s, _) => CommitInspector((TextBox)s!);
        }
    }

    private void RefreshInspector()
    {
        _refreshingInspector = true;
        try
        {
            var seg = SelectedSegment;
            SegmentGroup.Visibility = seg != null ? Visibility.Visible : Visibility.Collapsed;
            if (seg != null)
            {
                var media = _project.FindMedia(seg.MediaId);
                int idx = Timeline.SelectedIndex;
                SegmentGroup.Header = $"Segment {idx + 1} of {_project.Timeline.Main.Count}";
                SegMedia.Text = media?.FileName ?? "(missing)";
                SegMedia.ToolTip = media?.Path;
                SetBox(SegIn, seg.In.ToString(CultureInfo.InvariantCulture));
                SetBox(SegOut, seg.Out.ToString(CultureInfo.InvariantCulture));
                SegLength.Text = $"{seg.Length} frames ({Timecode.Format(_project.Settings.Fps.SecondsFor(seg.Length))})";
                SelectTag(SegFit, seg.Fit?.ToString() ?? "");
                SetBox(SegLabel, seg.Label ?? "");

                bool last = idx == _project.Timeline.Main.Count - 1;
                var t = seg.TransitionOut;
                TransKind.IsEnabled = !last;
                SelectTag(TransKind, (t?.Kind ?? TransitionKind.Cut).ToString());
                bool hasT = !last && t != null && t.Kind != TransitionKind.Cut;
                TransFrames.IsEnabled = hasT;
                TransColor.IsEnabled = hasT && t!.Kind == TransitionKind.FadeThroughColor;
                SetBox(TransFrames, (t?.Frames ?? 15).ToString(CultureInfo.InvariantCulture));
                SetBox(TransColor, (t?.Color ?? 0).ToString("X6", CultureInfo.InvariantCulture));
                TransKind.ToolTip = last ? "This is the last segment." : null;
            }

            var s = _project.Settings;
            ProjectFormatText.Text = $"{s.Width}×{s.Height}, {Dialogs.ProjectSettingsDialog.FormatFps(s.Fps)} fps, {s.PixelType}\n" +
                                     $"{s.AudioRate} Hz {(s.AudioChannels == 1 ? "mono" : s.AudioChannels == 2 ? "stereo" : s.AudioChannels + " channels")}, " +
                                     $"other shapes: {s.Fit.ToString().ToLowerInvariant()}";
            SetBox(FadeInBox, _project.Timeline.FadeInFrames.ToString(CultureInfo.InvariantCulture));
            SetBox(FadeOutBox, _project.Timeline.FadeOutFrames.ToString(CultureInfo.InvariantCulture));
            SetBox(FadeColorBox, _project.Timeline.FadeColor.ToString("X6", CultureInfo.InvariantCulture));
        }
        finally
        {
            _refreshingInspector = false;
        }
        RefreshMediaInfo();
    }

    /// <summary>Doesn't overwrite a box the user is typing in.</summary>
    private static void SetBox(TextBox box, string text)
    {
        if (!box.IsKeyboardFocused) box.Text = text;
    }

    private static void SelectTag(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
            if ((string?)item.Tag == tag) { box.SelectedItem = item; return; }
    }

    private void RefreshMediaInfo()
    {
        var m = SelectedMedia ?? (SelectedSegment is { } seg ? _project.FindMedia(seg.MediaId) : null);
        MediaGroup.Visibility = m != null ? Visibility.Visible : Visibility.Collapsed;
        if (m == null) return;
        var i = m.Info;
        var lines = new List<string> { m.FileName, m.Path };
        if (i != null)
        {
            if (i.HasVideo)
            {
                lines.Add($"Video: {i.VideoCodec} {i.Width}×{i.Height}, {i.PixelFormat}" + (i.BitDepth > 8 ? $" ({i.BitDepth}-bit)" : ""));
                if (m.Kind != MediaKind.Image)
                    lines.Add(i.IsVariableFrameRate ? "Frame rate: variable" : $"Frame rate: {i.Fps.Value:0.###} ({i.Fps})");
                if (i.IsFullRange) lines.Add("Full range (PC levels) – converted to TV range");
                if (i.HasAlpha) lines.Add("Has alpha (transparency)");
            }
            lines.Add(i.HasAudio ? $"Audio: {i.AudioCodec} {i.AudioRate} Hz, {i.AudioChannels} ch" : "No audio (silence is added)");
            if (i.DurationSeconds > 0) lines.Add($"Duration: {Timecode.Format(i.DurationSeconds)}");
        }
        if (m.FramesAt(_project.Settings.Fps) is int n)
            lines.Add($"{n} frames at {Dialogs.ProjectSettingsDialog.FormatFps(_project.Settings.Fps)} fps{(m.IsMeasured(_project.Settings.Fps) ? "" : " (estimated)")}");
        MediaInfoText.Text = string.Join("\n", lines);
        MediaGroup.Header = SelectedMedia != null ? "Media info" : "Media info (selected segment)";
    }

    private void CommitInspector(TextBox box)
    {
        if (_refreshingInspector) return;
        string text = box.Text.Trim();
        var seg = SelectedSegment;
        var tl = _project.Timeline;

        bool Int(out int v) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 0;
        bool Color(out int v) => int.TryParse(text.TrimStart('#', '$'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) && v <= 0xFFFFFF;

        void Apply(string label, Action change)
        {
            Checkpoint(label, "inspector:" + box.Name + ":" + Timeline.SelectedIndex);
            change();
            ProjectChanged();
        }

        int maxOut = seg != null && _project.FindMedia(seg.MediaId)?.FramesAt(_project.Settings.Fps) is int total ? total - 1 : int.MaxValue;

        switch (box.Name)
        {
            case nameof(SegIn) when seg != null && Int(out int v) && v != seg.In:
                Apply("Change in point", () => { seg.In = Math.Min(v, seg.Out); });
                break;
            case nameof(SegOut) when seg != null && Int(out int v) && v != seg.Out:
                Apply("Change out point", () => { seg.Out = Math.Clamp(v, seg.In, maxOut); });
                break;
            case nameof(SegLabel) when seg != null && text != (seg.Label ?? ""):
                Apply("Change label", () => seg.Label = text.Length == 0 ? null : text);
                break;
            case nameof(TransFrames) when seg?.TransitionOut != null && Int(out int v) && v != seg.TransitionOut.Frames:
                Apply("Change transition length", () => seg.TransitionOut!.Frames = Math.Max(1, v));
                break;
            case nameof(TransColor) when seg?.TransitionOut != null && Color(out int c) && c != seg.TransitionOut.Color:
                Apply("Change transition colour", () => seg.TransitionOut!.Color = c);
                break;
            case nameof(FadeInBox) when Int(out int v) && v != tl.FadeInFrames:
                Apply("Change fade in", () => tl.FadeInFrames = v);
                break;
            case nameof(FadeOutBox) when Int(out int v) && v != tl.FadeOutFrames:
                Apply("Change fade out", () => tl.FadeOutFrames = v);
                break;
            case nameof(FadeColorBox) when Color(out int c) && c != tl.FadeColor:
                Apply("Change fade colour", () => tl.FadeColor = c);
                break;
            default:
                // Invalid or unchanged: show the current value again.
                if (!box.IsKeyboardFocused || Keyboard.IsKeyDown(Key.Enter)) { box.Text = ""; RefreshInspectorForce(); }
                break;
        }
    }

    private void RefreshInspectorForce()
    {
        Keyboard.ClearFocus();
        RefreshInspector();
    }

    private void OnSegFitChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingInspector || SelectedSegment is not { } seg || SegFit.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        FitMode? fit = tag.Length == 0 ? null : Enum.Parse<FitMode>(tag);
        if (fit == seg.Fit) return;
        Checkpoint("Change shape");
        seg.Fit = fit;
        ProjectChanged();
    }

    private void OnTransKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingInspector || SelectedSegment is not { } seg || TransKind.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var kind = Enum.Parse<TransitionKind>(tag);
        if (kind == (seg.TransitionOut?.Kind ?? TransitionKind.Cut)) return;
        Checkpoint("Change transition");
        if (kind == TransitionKind.Cut) seg.TransitionOut = null;
        else
        {
            seg.TransitionOut ??= new Transition { Frames = Math.Max(1, _project.Settings.Fps.FramesFor(0.5)) };
            seg.TransitionOut.Kind = kind;
        }
        ProjectChanged();
    }
}
