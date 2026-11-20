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

    private TextItem? SelectedText =>
        Timeline.Selection is { Kind: TimelineItemKind.Text, Index: var i } && i < _project.Timeline.Texts.Count
            ? _project.Timeline.Texts[i] : null;

    private AudioClip? SelectedAudio =>
        Timeline.Selection is { Kind: TimelineItemKind.Audio, Index: var i } && i < _project.Timeline.Audio.Count
            ? _project.Timeline.Audio[i] : null;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private void HookInspector()
    {
        TextBox[] boxes =
        [
            SegIn, SegOut, SegLabel, SegVolume, TransFrames, TransColor, FadeInBox, FadeOutBox, FadeColorBox,
            TextBody, TextStart, TextLength, TextFont, TextSize, TextColor, TextHalo, TextX, TextY, TextFadeIn, TextFadeOut,
            AudioStart, AudioIn, AudioOut, AudioVolume, AudioMainVolume, AudioFadeIn, AudioFadeOut, AudioLabel,
        ];
        foreach (var box in boxes)
        {
            box.PreviewKeyDown += (s, e) =>
            {
                var b = (TextBox)s!;
                // Multiline boxes take Enter as a new line; Ctrl+Enter applies.
                bool apply = e.Key == Key.Enter && (!b.AcceptsReturn || Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                if (apply) { CommitInspector(b); e.Handled = true; }
                else if (e.Key == Key.Escape) { RefreshInspectorForce(); e.Handled = true; }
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
            if (seg != null) RefreshSegmentPanel(seg);
            var text = SelectedText;
            TextGroup.Visibility = text != null ? Visibility.Visible : Visibility.Collapsed;
            if (text != null) RefreshTextPanel(text);
            var audio = SelectedAudio;
            AudioGroup.Visibility = audio != null ? Visibility.Visible : Visibility.Collapsed;
            if (audio != null) RefreshAudioPanel(audio);

            var s = _project.Settings;
            ProjectFormatText.Text = $"{s.Width}×{s.Height}, {Dialogs.ProjectSettingsDialog.FormatFps(s.Fps)} fps, {s.PixelType}\n" +
                                     $"{s.AudioRate} Hz {(s.AudioChannels == 1 ? "mono" : s.AudioChannels == 2 ? "stereo" : s.AudioChannels + " channels")}, " +
                                     $"other shapes: {s.Fit.ToString().ToLowerInvariant()}";
            SetBox(FadeInBox, Int(_project.Timeline.FadeInFrames));
            SetBox(FadeOutBox, Int(_project.Timeline.FadeOutFrames));
            SetBox(FadeColorBox, Hex(_project.Timeline.FadeColor));
        }
        finally
        {
            _refreshingInspector = false;
        }
        RefreshMediaInfo();
    }

    private void RefreshSegmentPanel(Segment seg)
    {
        var media = _project.FindMedia(seg.MediaId);
        int idx = Timeline.SelectedIndex;
        SegmentGroup.Header = $"Segment {idx + 1} of {_project.Timeline.Main.Count}";
        SegMedia.Text = media?.FileName ?? "(missing)";
        SegMedia.ToolTip = media?.Path;
        SetBox(SegIn, Int(seg.In));
        SetBox(SegOut, Int(seg.Out));
        SegLength.Text = $"{seg.Length} frames ({Duration(seg.Length)})";
        SelectTag(SegFit, seg.Fit?.ToString() ?? "");
        SetBox(SegLabel, seg.Label ?? "");
        SetBox(SegVolume, Num(seg.Volume));

        bool last = idx == _project.Timeline.Main.Count - 1;
        var t = seg.TransitionOut;
        TransKind.IsEnabled = !last;
        SelectTag(TransKind, (t?.Kind ?? TransitionKind.Cut).ToString());
        bool hasT = !last && t != null && t.Kind != TransitionKind.Cut;
        TransFrames.IsEnabled = hasT;
        TransColor.IsEnabled = hasT && t!.Kind == TransitionKind.FadeThroughColor;
        SetBox(TransFrames, Int(t?.Frames ?? 15));
        SetBox(TransColor, Hex(t?.Color ?? 0));
        TransKind.ToolTip = last ? "This is the last segment." : null;
    }

    private void RefreshTextPanel(TextItem t)
    {
        TextGroup.Header = $"Text (lane {t.Lane + 1}, frames {t.Start}–{t.End}, {Duration(t.Length)})";
        SetBox(TextBody, t.Text);
        SetBox(TextStart, Int(t.Start));
        SetBox(TextLength, Int(t.Length));
        SetBox(TextFont, t.Font);
        SetBox(TextSize, Num(t.Size));
        SetBox(TextColor, Hex(t.Color));
        SetBox(TextHalo, t.HaloColor is int h ? Hex(h) : "");
        TextBold.IsChecked = t.Bold;
        TextItalic.IsChecked = t.Italic;
        SelectTag(TextAlign, Int(Math.Clamp(t.Align, 1, 9)));
        SetBox(TextX, t.X is double x ? Num(x) : "");
        SetBox(TextY, t.Y is double y ? Num(y) : "");
        SetBox(TextFadeIn, Int(t.FadeIn));
        SetBox(TextFadeOut, Int(t.FadeOut));
    }

    private void RefreshAudioPanel(AudioClip a)
    {
        var media = _project.FindMedia(a.MediaId);
        AudioGroup.Header = $"Audio clip (lane {a.Lane + 1})";
        AudioMedia.Text = media?.FileName ?? "(missing)";
        AudioMedia.ToolTip = media?.Path;
        SetBox(AudioStart, Int(a.Start));
        SetBox(AudioIn, Int(a.In));
        SetBox(AudioOut, Int(a.Out));
        AudioLength.Text = $"{a.Length} frames ({Duration(a.Length)}), timeline {a.Start}–{a.End}";
        SetBox(AudioVolume, Num(a.Volume));
        SetBox(AudioMainVolume, Num(a.MainVolume));
        SetBox(AudioFadeIn, Int(a.FadeIn));
        SetBox(AudioFadeOut, Int(a.FadeOut));
        SetBox(AudioLabel, a.Label ?? "");
    }

    private static string Int(int v) => v.ToString(Inv);
    private static string Hex(int v) => v.ToString("X6", Inv);
    private static string Num(double v) => v.ToString("0.###", Inv);
    private string Duration(int frames) => Timecode.Format(_project.Settings.Fps.SecondsFor(frames));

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
        var m = SelectedMedia
                ?? (SelectedSegment is { } seg ? _project.FindMedia(seg.MediaId) : null)
                ?? (SelectedAudio is { } clip ? _project.FindMedia(clip.MediaId) : null);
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
        if (m.AudioReplacementId != null)
            lines.Add($"Audio replaced by: {_project.FindMedia(m.AudioReplacementId)?.FileName ?? "(missing)"}");
        if (m.FramesAt(_project.Settings.Fps) is int n)
            lines.Add($"{n} frames at {Dialogs.ProjectSettingsDialog.FormatFps(_project.Settings.Fps)} fps{(m.IsMeasured(_project.Settings.Fps) ? "" : " (estimated)")}");
        MediaInfoText.Text = string.Join("\n", lines);
        MediaGroup.Header = SelectedMedia != null ? "Media info"
            : SelectedAudio != null ? "Media info (selected audio clip)" : "Media info (selected segment)";
    }

    private void CommitInspector(TextBox box)
    {
        if (_refreshingInspector) return;
        string text = box.Text.Trim();
        var seg = SelectedSegment;
        var txt = SelectedText;
        var clip = SelectedAudio;
        var tl = _project.Timeline;

        bool Int(out int v) => int.TryParse(text, NumberStyles.Integer, Inv, out v) && v >= 0;
        bool Number(out double v) => double.TryParse(text, NumberStyles.Float, Inv, out v) && v >= 0 && double.IsFinite(v);
        bool Color(out int v) => int.TryParse(text.TrimStart('#', '$'), NumberStyles.HexNumber, Inv, out v) && v is >= 0 and <= 0xFFFFFF;
        // Empty = null (e.g. "no outline", "default position").
        bool OptColor(out int? v) { v = null; if (text.Length == 0) return true; bool ok = Color(out int c); v = c; return ok; }
        bool OptNumber(out double? v)
        {
            v = null;
            if (text.Length == 0) return true;
            bool ok = double.TryParse(text, NumberStyles.Float, Inv, out double d) && double.IsFinite(d);
            v = d;
            return ok;
        }

        void Apply(string label, Action change)
        {
            Checkpoint(label, "inspector:" + box.Name + ":" + Timeline.Selection);
            change();
            ProjectChanged();
        }

        int MaxFrame(string? mediaId) => mediaId != null && _project.FindMedia(mediaId)?.FramesAt(_project.Settings.Fps) is int total ? total - 1 : int.MaxValue;

        switch (box.Name)
        {
            // Segment
            case nameof(SegIn) when seg != null && Int(out int v) && v != seg.In:
                Apply("Change in point", () => seg.In = Math.Min(v, seg.Out));
                break;
            case nameof(SegOut) when seg != null && Int(out int v) && v != seg.Out:
                Apply("Change out point", () => seg.Out = Math.Clamp(v, seg.In, MaxFrame(seg.MediaId)));
                break;
            case nameof(SegLabel) when seg != null && text != (seg.Label ?? ""):
                Apply("Change label", () => seg.Label = text.Length == 0 ? null : text);
                break;
            case nameof(SegVolume) when seg != null && Number(out double v) && v != seg.Volume:
                Apply("Change segment volume", () => seg.Volume = v);
                break;
            case nameof(TransFrames) when seg?.TransitionOut != null && Int(out int v) && v != seg.TransitionOut.Frames:
                Apply("Change transition length", () => seg.TransitionOut!.Frames = Math.Max(1, v));
                break;
            case nameof(TransColor) when seg?.TransitionOut != null && Color(out int c) && c != seg.TransitionOut.Color:
                Apply("Change transition colour", () => seg.TransitionOut!.Color = c);
                break;

            // Text
            case nameof(TextBody) when txt != null && NormalizeNewlines(box.Text) is var body && body != txt.Text:
                Apply("Change text", () => txt.Text = body);
                break;
            case nameof(TextStart) when txt != null && Int(out int v) && v != txt.Start:
                Apply("Move text", () => txt.Start = v);
                break;
            case nameof(TextLength) when txt != null && Int(out int v) && v > 0 && v != txt.Length:
                Apply("Change text length", () => txt.Length = v);
                break;
            case nameof(TextFont) when txt != null && text.Length > 0 && text != txt.Font:
                Apply("Change font", () => txt.Font = text);
                break;
            case nameof(TextSize) when txt != null && Number(out double v) && v > 0 && v != txt.Size:
                Apply("Change text size", () => txt.Size = v);
                break;
            case nameof(TextColor) when txt != null && Color(out int c) && c != txt.Color:
                Apply("Change text colour", () => txt.Color = c);
                break;
            case nameof(TextHalo) when txt != null && OptColor(out int? c) && c != txt.HaloColor:
                Apply("Change outline", () => txt.HaloColor = c);
                break;
            case nameof(TextX) when txt != null && OptNumber(out double? v) && v != txt.X:
                Apply("Change text position", () => txt.X = v);
                break;
            case nameof(TextY) when txt != null && OptNumber(out double? v) && v != txt.Y:
                Apply("Change text position", () => txt.Y = v);
                break;
            case nameof(TextFadeIn) when txt != null && Int(out int v) && v != txt.FadeIn:
                Apply("Change text fade", () => txt.FadeIn = v);
                break;
            case nameof(TextFadeOut) when txt != null && Int(out int v) && v != txt.FadeOut:
                Apply("Change text fade", () => txt.FadeOut = v);
                break;

            // Audio clip
            case nameof(AudioStart) when clip != null && Int(out int v) && v != clip.Start:
                Apply("Move audio clip", () => clip.Start = v);
                break;
            case nameof(AudioIn) when clip != null && Int(out int v) && v != clip.In:
                Apply("Change audio in point", () => clip.In = Math.Min(v, clip.Out));
                break;
            case nameof(AudioOut) when clip != null && Int(out int v) && v != clip.Out:
                Apply("Change audio out point", () => clip.Out = Math.Clamp(v, clip.In, Math.Max(clip.Out, MaxFrame(clip.MediaId))));
                break;
            case nameof(AudioVolume) when clip != null && Number(out double v) && v != clip.Volume:
                Apply("Change audio volume", () => clip.Volume = v);
                break;
            case nameof(AudioMainVolume) when clip != null && Number(out double v) && v != clip.MainVolume:
                Apply("Change main volume", () => clip.MainVolume = v);
                break;
            case nameof(AudioFadeIn) when clip != null && Int(out int v) && v != clip.FadeIn:
                Apply("Change audio fade", () => clip.FadeIn = v);
                break;
            case nameof(AudioFadeOut) when clip != null && Int(out int v) && v != clip.FadeOut:
                Apply("Change audio fade", () => clip.FadeOut = v);
                break;
            case nameof(AudioLabel) when clip != null && text != (clip.Label ?? ""):
                Apply("Change label", () => clip.Label = text.Length == 0 ? null : text);
                break;

            // Project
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

    private static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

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

    private void OnTextStyleClick(object sender, RoutedEventArgs e)
    {
        if (_refreshingInspector || SelectedText is not { } t) return;
        bool bold = TextBold.IsChecked == true, italic = TextItalic.IsChecked == true;
        if (bold == t.Bold && italic == t.Italic) return;
        Checkpoint("Change text style");
        (t.Bold, t.Italic) = (bold, italic);
        ProjectChanged();
    }

    private void OnTextAlignChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingInspector || SelectedText is not { } t || TextAlign.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        int align = int.Parse(tag, Inv);
        if (align == t.Align) return;
        Checkpoint("Change text alignment");
        t.Align = align;
        ProjectChanged();
    }
}
