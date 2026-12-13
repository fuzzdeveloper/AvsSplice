// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Controls;

public partial class InspectorPanel : UserControl
{
    private bool _refreshingInspector;
    private bool _showingInspectorError;
    private TextBox? _committingInspectorBox;
    private readonly Dictionary<TextBox, int> _displayedTiming = [];

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private IInspectorEditor? _editor;
    private IInspectorEditor Editor => _editor ?? throw new InvalidOperationException("Inspector is not attached to an editor.");

    public InspectorPanel()
    {
        InitializeComponent();
        HookInspector();
    }

    internal void Attach(IInspectorEditor editor) => _editor = editor;

    internal void FocusTextBody()
    {
        TextBody.Focus();
        TextBody.SelectAll();
    }

    private Project _project => Editor.Project;
    private Timeline CurrentTimeline => Editor.CurrentTimeline;
    private Group? CurrentGroup => Editor.CurrentGroup;
    private bool SimpleMode => Editor.SimpleMode;
    private Segment? SelectedSegment => Editor.SelectedSegment;
    private OverlayItem? SelectedOverlay => Editor.SelectedOverlay;
    private TextItem? SelectedText => Editor.SelectedText;
    private AudioClip? SelectedAudio => Editor.SelectedAudio;
    private MediaItem? SelectedMedia => Editor.SelectedMedia;

    private void Checkpoint(string label, string? key = null) => Editor.Checkpoint(label, key);
    private void ProjectChanged() => Editor.ProjectChanged();
    private void SetStatus(string text) => Editor.SetStatus(text);
    private void FocusTimeline() => Editor.FocusTimeline();

    private void OnGroupSelection(object sender, RoutedEventArgs e) => Editor.GroupSelection();
    private void OnOpenGroup(object sender, RoutedEventArgs e) => Editor.OpenGroup();
    private void OnUngroup(object sender, RoutedEventArgs e) => Editor.Ungroup();
    private void OnProjectSettings(object sender, RoutedEventArgs e) => Editor.ProjectSettings();
    private void OnProjectCustomCode(object sender, RoutedEventArgs e) => Editor.ProjectCustomCode();
    private void OnEditItemCustomCode(object sender, RoutedEventArgs e) => Editor.ItemCustomCode();

    private void HookInspector()
    {
        TextBox[] boxes =
        [
            SegIn, SegOut, SegLength, SegBlankColor, SegSpeed, SegLoops, SegCropLeft, SegCropTop, SegCropRight, SegCropBottom,
            SegLabel, SegVolume, TransFrames, TransColor, FadeInBox, FadeOutBox, FadeInColorBox, FadeOutColorBox,
            OverlayStart, OverlayLength, OverlayIn, OverlayOpacity, OverlayX, OverlayY, OverlayWidth, OverlayHeight,
            OverlayColor, OverlayStrength, OverlayLabel, OverlayKeyColor, OverlayKeyTolerance, OverlayFadeIn, OverlayFadeOut,
            TextBody, TextStart, TextLength, TextFont, TextSize, TextColor, TextHalo, TextOpacity, TextX, TextY, TextFadeIn, TextFadeOut,
            AudioStart, AudioLength, AudioIn, AudioVolume, AudioMainVolume, AudioFadeIn, AudioFadeOut, AudioLabel,
        ];
        foreach (var box in boxes)
        {
            box.PreviewKeyDown += (s, e) =>
            {
                var b = (TextBox)s!;
                // The colour-picker button must keep its own Enter/Space keyboard activation.
                if (!b.IsKeyboardFocused) return;
                // Multiline boxes take Enter as a new line; Ctrl+Enter applies.
                bool apply = e.Key == Key.Enter && (!b.AcceptsReturn || Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
                if (apply) { CommitInspector(b); e.Handled = true; }
                else if (e.Key == Key.Escape) { RefreshInspectorForce(); e.Handled = true; }
            };
            box.LostKeyboardFocus += (s, _) => CommitInspector((TextBox)s!);
            if (box is ColorHexBox colorBox)
                colorBox.ColorChosen += (_, _) => CommitInspector(colorBox);
        }
    }

    internal void RefreshInspector()
    {
        if (_editor == null) return;
        _refreshingInspector = true;
        try
        {
            bool multi = Editor.MultiSelectMode && Editor.MultiSelection.Count > 0;
            MultiGroup.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
            if (multi)
            {
                var sel = Editor.MultiSelection;
                int clips = sel.Count(x => x.Kind == TimelineItemKind.Segment);
                int ov = sel.Count(x => x.Kind == TimelineItemKind.Overlay);
                int tx = sel.Count(x => x.Kind == TimelineItemKind.Text);
                int au = sel.Count(x => x.Kind == TimelineItemKind.Audio);
                MultiInfoText.Text = $"{sel.Count} item(s) selected: {clips} video, {ov} overlay, {tx} text, {au} audio. " +
                                     "Group them into one clip, or click items to toggle them. Press Group with nothing selected (or Escape) to turn this off.";
            }

            var seg = SelectedSegment;
            SegmentGroup.Visibility = seg != null && !multi ? Visibility.Visible : Visibility.Collapsed;
            if (seg != null) RefreshSegmentPanel(seg);
            var overlay = SelectedOverlay;
            OverlayGroup.Visibility = overlay != null && !multi ? Visibility.Visible : Visibility.Collapsed;
            if (overlay != null) RefreshOverlayPanel(overlay);
            var text = SelectedText;
            TextGroup.Visibility = text != null && !multi ? Visibility.Visible : Visibility.Collapsed;
            if (text != null) RefreshTextPanel(text);
            var audio = SelectedAudio;
            AudioGroup.Visibility = audio != null && !multi ? Visibility.Visible : Visibility.Collapsed;
            if (audio != null) RefreshAudioPanel(audio);

            ProjectWideButtons.Visibility = CurrentGroup == null ? Visibility.Visible : Visibility.Collapsed;
            var advanced = SimpleMode ? Visibility.Collapsed : Visibility.Visible;
            foreach (var element in new UIElement[] { OpenGroupButton, UngroupGroupButton,
                SegmentCodeButton, OverlayCodeButton, TextCodeButton, AudioCodeButton, ProjectOpeningCodeButton })
                element.Visibility = advanced;
            TransLengthLabel.Text = SimpleMode ? "Seconds" : "Frames";

            var s = _project.Settings;
            ProjectFormatText.Text = $"{s.Width}×{s.Height}, {Dialogs.ProjectSettingsDialog.FormatFps(s.Fps)} fps, {s.PixelType}\n" +
                                     $"{s.AudioRate} Hz {(s.AudioChannels == 1 ? "mono" : s.AudioChannels == 2 ? "stereo" : s.AudioChannels + " channels")}, " +
                                     $"scaling: {s.Fit.ToString().ToLowerInvariant()}";
            ProjectFormatText.Visibility = CurrentGroup == null ? Visibility.Visible : Visibility.Collapsed;
            ProjectPanel.Header = CurrentGroup is { } openGroup ? $"Group ({_project.GroupLabel(openGroup)})" : "Project";
            SetTimingBox(FadeInBox, CurrentTimeline.FadeInFrames);
            SetTimingBox(FadeOutBox, CurrentTimeline.FadeOutFrames);
            SetBox(FadeInColorBox, Hex(CurrentTimeline.FadeInColor));
            SetBox(FadeOutColorBox, Hex(CurrentTimeline.FadeOutColor));
        }
        finally
        {
            _refreshingInspector = false;
        }
        RefreshMediaInfo();
    }

    /// <summary>
    /// The group extras shown at the top of the clip panel: what is inside, how long it is, and
    /// the Open/Ungroup buttons. A group clip has no name of its own any more — its label is the
    /// name — so there is no separate "Group" panel and no name box.
    /// </summary>
    private void RefreshGroupBlock(Segment seg, Group? group)
    {
        if (group == null)
        {
            GroupStats.Text = "The group definition is missing.";
            return;
        }
        var content = group.Content;
        int len = content.LayoutMain().Length;
        GroupStats.Text = $"{content.Main.Count} video clip(s), {content.Overlays.Count} overlay(s), " +
                          $"{content.Texts.Count} text(s), {content.Audio.Count} audio clip(s).\n" +
                          $"Content length: {len} frames; clip shows {seg.In}–{seg.Out} ({seg.Length} frames)";
    }

    private void RefreshSegmentPanel(Segment seg)
    {
        var media = seg.IsGroup ? null : _project.FindMedia(seg.MediaId);
        var group = seg.IsGroup ? _project.FindGroup(seg.GroupId) : null;
        int idx = Editor.Selection.Index;
        SegmentGroup.Header = $"Segment {idx + 1} of {CurrentTimeline.Main.Count}";
        GroupBlock.Visibility = seg.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        if (seg.IsGroup) RefreshGroupBlock(seg, group);
        SegMedia.Text = seg.IsGroup ? "(group)" : seg.IsBlank ? "(blank)" : media?.FileName ?? "(missing)";
        // A group clip has no media, crop or scaling; only its output trim, speed/loops,
        // volume, label and transition apply.
        foreach (UIElement field in SegmentFields.Children)
        {
            int row = Grid.GetRow(field);
            if (seg.IsGroup && row is 8 or 9)
            {
                field.Visibility = Visibility.Collapsed;
                continue;
            }
            if (row is 4 or 5 or 7 or 8 or 9 || (row == 10 && Grid.GetColumn(field) >= 2))
                field.Visibility = seg.IsBlank || (SimpleMode && row is 7 or 8) ? Visibility.Collapsed : Visibility.Visible;
        }
        SegBlankColorLabel.Visibility = SegBlankColor.Visibility = seg.IsBlank && !seg.IsGroup ? Visibility.Visible : Visibility.Collapsed;
        SetBox(SegBlankColor, Hex(seg.BlankColor ?? 0));
        SegMedia.ToolTip = seg.IsGroup ? "Double-click the clip to edit its contents" : media?.Path;
        SegIn.ToolTip = seg.IsGroup ? "First frame of the group's output (trim)" : "Where to begin playback of source (increase to trim start)";
        SegOut.ToolTip = seg.IsGroup ? "Last frame of the group's output (trim)" : "Where to end playback of source (decrease to trim end)";
        SetTimingBox(SegIn, seg.In);
        SetTimingBox(SegOut, seg.Out);
        int start = CurrentTimeline.LayoutMain().Starts[idx];
        SetTimingBox(SegStart, start);
        SetTimingBox(SegLength, seg.Length);
        SegLength.ToolTip = seg.IsBlank ? "Duration of the blank clip"
            : "Duration after speed and loops; adjusts Out within the source remaining after In, rounded to an achievable duration";
        SegProjectRange.Text = ProjectRange(start, seg.Length);
        SetBox(SegSpeed, Num(seg.Speed));
        SetBox(SegLoops, Int(seg.Loops));
        var crop = seg.Crop ?? new CropRect();
        SetBox(SegCropLeft, Int(crop.Left));
        SetBox(SegCropTop, Int(crop.Top));
        SetBox(SegCropRight, Int(crop.Right));
        SetBox(SegCropBottom, Int(crop.Bottom));
        SelectTag(SegFit, seg.Fit?.ToString() ?? "");
        SetBox(SegLabel, seg.Label ?? "");
        SegLabel.ToolTip = seg.IsGroup
            ? "Name of this group: the timeline, breadcrumb, panel title and messages all use it"
            : "Shown on the timeline instead of the media file name";
        SetBox(SegVolume, Num(seg.Volume));

        bool last = idx == CurrentTimeline.Main.Count - 1;
        var t = seg.TransitionOut;
        TransKind.IsEnabled = !last;
        SelectTag(TransKind, (t?.Kind ?? TransitionKind.Cut).ToString());
        bool hasT = !last && t != null && t.Kind != TransitionKind.Cut;
        TransFrames.IsEnabled = hasT;
        TransColor.IsEnabled = hasT && t!.UsesColor;
        SetTimingBox(TransFrames, t?.Frames ?? 15);
        SetBox(TransColor, Hex(t?.Color ?? 0));
        TransKind.ToolTip = last ? "This is the last segment." : null;
    }

    private void RefreshOverlayPanel(OverlayItem o)
    {
        var media = o.Kind == OverlayKind.Media ? _project.FindMedia(o.MediaId) : null;
        OverlayGroup.Header = $"Overlay (lane {o.Lane + 1})";
        OverlayMedia.Text = o.Kind switch
        {
            OverlayKind.Box => "(box)",
            OverlayKind.Blur => "(blur)",
            _ => media?.FileName ?? "(missing media)",
        };
        OverlayMedia.ToolTip = media?.Path;
        SetTimingBox(OverlayStart, o.Start);
        SetTimingBox(OverlayLength, o.Length);
        OverlayProjectRange.Text = ProjectRange(o.Start, o.Length);
        SetTimingBox(OverlayIn, o.In);
        SetTimingBox(OverlayOut, o.Out);
        SetBox(OverlayOpacity, Num(o.Opacity));
        SetBox(OverlayWidth, o.Width is int w ? Int(w) : "");
        SetBox(OverlayHeight, o.Height is int h ? Int(h) : "");
        SetBox(OverlayColor, Hex(o.BoxColor));
        SetBox(OverlayStrength, Int(o.BlurStrength));
        SetBox(OverlayLabel, o.Label ?? "");
        SetBox(OverlayKeyColor, Hex(o.KeyColor));
        SetBox(OverlayKeyTolerance, Int(o.KeyTolerance));
        SetTimingBox(OverlayFadeIn, o.FadeIn);
        SetTimingBox(OverlayFadeOut, o.FadeOut);
        SelectTag(OverlayModeBox, o.Mode.ToString());
        SelectTag(OverlayMaskBox, o.Mask.ToString());

        bool box = o.Kind == OverlayKind.Box;
        bool blur = o.Kind == OverlayKind.Blur;
        bool sized = box || blur;
        // The in point only means something for video: a still or a box always shows the same picture.
        bool source = Edits.OverlayHasSource(_project, o);
        foreach (var field in new UIElement[] { OverlaySourceHeader, OverlayInLabel, OverlayIn, OverlayOutLabel, OverlayOut })
            field.Visibility = source ? Visibility.Visible : Visibility.Collapsed;
        OverlayColor.IsEnabled = box;
        // A blur has a strength where the others have a colour.
        OverlayColor.Visibility = OverlayColorLabel.Visibility = blur ? Visibility.Collapsed : Visibility.Visible;
        OverlayStrength.Visibility = OverlayStrengthLabel.Visibility = blur ? Visibility.Visible : Visibility.Collapsed;
        OverlayWidth.ToolTip = sized ? "Width in pixels (required)" : "Pixels; empty = native width (a size stretches the overlay)";
        OverlayHeight.ToolTip = sized ? "Height in pixels (required)" : "Pixels; empty = native height";
        // Blurs always replace the region with its blurred copy: no blend mode or mask.
        OverlayModeBox.IsEnabled = !blur;
        OverlayMaskBox.IsEnabled = !blur;
        OverlayModeBox.ToolTip = blur ? "Not used by blur boxes" : null;
        OverlayMaskBox.ToolTip = blur ? "Not used by blur boxes" : null;
        bool key = !blur && o.Mask == OverlayMask.ColorKey;
        OverlayKeyColor.IsEnabled = key;
        OverlayKeyTolerance.IsEnabled = key;
        OverlayMaskMediaBox.IsEnabled = !blur && o.Mask == OverlayMask.MaskClip;

        // Rebuilt every refresh: the list of media that can supply a mask.
        OverlayMaskMediaBox.Items.Clear();
        OverlayMaskMediaBox.Items.Add(new ComboBoxItem { Content = "(none)", Tag = "" });
        foreach (var m in _project.Media.Where(m => m.Kind != MediaKind.Audio))
            OverlayMaskMediaBox.Items.Add(new ComboBoxItem { Content = m.FileName, Tag = m.Id });
        SelectTag(OverlayMaskMediaBox, o.MaskMediaId ?? "");
        RefreshOverlayMotion(o);
    }

    private void RefreshTextPanel(TextItem t)
    {
        TextGroup.Header = $"Text (lane {t.Lane + 1})";
        TextProjectRange.Text = ProjectRange(t.Start, t.Length);
        SetBox(TextBody, t.Text);
        SetTimingBox(TextStart, t.Start);
        SetTimingBox(TextLength, t.Length);
        SetBox(TextFont, t.Font);
        SetBox(TextSize, Num(t.Size));
        SetBox(TextColor, Hex(t.Color));
        SetBox(TextHalo, t.HaloColor is int h ? Hex(h) : "");
        TextBold.IsChecked = t.Bold;
        TextItalic.IsChecked = t.Italic;
        SelectTag(TextAlign, Int(Math.Clamp(t.Align, 1, 9)));
        SetBox(TextOpacity, Num(t.Opacity));
        SetBox(TextX, t.X is double x ? Num(x) : "");
        SetBox(TextY, t.Y is double y ? Num(y) : "");
        SetTimingBox(TextFadeIn, t.FadeIn);
        SetTimingBox(TextFadeOut, t.FadeOut);
        RefreshTextMotion(t);
    }

    private void RefreshAudioPanel(AudioClip a)
    {
        var media = _project.FindMedia(a.MediaId);
        AudioGroup.Header = $"Audio clip (lane {a.Lane + 1})";
        AudioMedia.Text = media?.FileName ?? "(missing)";
        AudioMedia.ToolTip = media?.Path;
        SetTimingBox(AudioStart, a.Start);
        SetTimingBox(AudioIn, a.In);
        SetTimingBox(AudioOut, a.Out);
        SetTimingBox(AudioLength, a.Length);
        AudioProjectRange.Text = ProjectRange(a.Start, a.Length);
        SetBox(AudioVolume, Num(a.Volume));
        SetBox(AudioMainVolume, Num(a.MainVolume));
        SetTimingBox(AudioFadeIn, a.FadeIn);
        SetTimingBox(AudioFadeOut, a.FadeOut);
        SetBox(AudioLabel, a.Label ?? "");
    }

    private static bool IsTimingBox(TextBox box) => box.Name is
        nameof(SegIn) or nameof(SegOut) or nameof(SegLength) or nameof(TransFrames) or
        nameof(OverlayStart) or nameof(OverlayLength) or nameof(OverlayIn) or nameof(OverlayFadeIn) or nameof(OverlayFadeOut) or
        nameof(TextStart) or nameof(TextLength) or nameof(TextFadeIn) or nameof(TextFadeOut) or
        nameof(AudioStart) or nameof(AudioLength) or nameof(AudioIn) or nameof(AudioFadeIn) or nameof(AudioFadeOut) or
        nameof(FadeInBox) or nameof(FadeOutBox);

    private void SetTimingBox(TextBox box, int frames)
    {
        if (!box.IsReadOnly && box.IsKeyboardFocused && box != _committingInspectorBox) return;
        _displayedTiming[box] = frames;
        box.Text = TimingInput.Format(frames, _project.Settings.Fps, SimpleMode);
    }

    private static string Int(int v) => v.ToString(Inv);
    private static string Hex(int v) => v.ToString("X6", Inv);
    private static string Num(double v) => v.ToString("0.###", Inv);
    private string ProjectRange(int start, int length) =>
        $"Position: {start}–{start + length - 1} · Length: {length}/{_project.Settings.Fps.SecondsFor(length).ToString("0.###", Inv)}s";

    /// <summary>Doesn't overwrite a box the user is typing in.</summary>
    private void SetBox(TextBox box, string text)
    {
        if (box.IsReadOnly || !box.IsKeyboardFocused || box == _committingInspectorBox) box.Text = text;
    }

    private static void SelectTag(ComboBox box, string tag)
    {
        foreach (ComboBoxItem item in box.Items)
            if ((string?)item.Tag == tag) { box.SelectedItem = item; return; }
    }

    internal void RefreshMediaInfo()
    {
        if (_editor == null) return;
        var m = SelectedMedia
                ?? (SelectedSegment is { } seg ? _project.FindMedia(seg.MediaId) : null)
                ?? (SelectedAudio is { } clip ? _project.FindMedia(clip.MediaId) : null)
                ?? (SelectedOverlay is { Kind: OverlayKind.Media } ov ? _project.FindMedia(ov.MediaId) : null);
        MediaGroup.Visibility = m != null ? Visibility.Visible : Visibility.Collapsed;
        if (m == null) return;
        var i = m.Info;
        var lines = new List<string> { m.FileName, m.Path };
        if (!System.IO.File.Exists(m.Path))
            lines.Add("File not found – right-click the bin row → Media file → Locate file…");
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
            : SelectedOverlay != null ? "Media info (selected overlay)"
            : SelectedAudio != null ? "Media info (selected audio clip)" : "Media info (selected segment)";
    }

    private void CommitInspector(TextBox box)
    {
        if (_editor == null || _refreshingInspector || _showingInspectorError || box.IsReadOnly || !box.IsVisible) return;
        string text = box.Text.Trim();
        var seg = SelectedSegment;
        var ovl = SelectedOverlay;
        var txt = SelectedText;
        var clip = SelectedAudio;
        var tl = CurrentTimeline;

        bool Int(out int v) => IsTimingBox(box)
            ? TimingInput.TryParse(text, _project.Settings.Fps, SimpleMode, _displayedTiming.GetValueOrDefault(box), out v)
            : int.TryParse(text, NumberStyles.Integer, Inv, out v) && v >= 0;
        // Crop: empty = 0.
        bool CropValue(out int v) { v = 0; return text.Length == 0 || Int(out v); }
        // X/Y may be negative (an overlay can sit partly off screen).
        bool SignedInt(out int v) => int.TryParse(text, NumberStyles.Integer, Inv, out v);
        bool OptInt(out int? v)
        {
            v = null;
            if (text.Length == 0) return true;
            if (!int.TryParse(text, NumberStyles.Integer, Inv, out int i) || i <= 0) return false;
            v = i;
            return true;
        }
        bool Unit(out double v) => double.TryParse(text, NumberStyles.Float, Inv, out v) && v is >= 0 and <= 1;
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
            Checkpoint(label, "inspector:" + box.Name + ":" + Editor.Selection);
            change();
            // Show the accepted/clamped value even when Enter leaves this box focused.
            _committingInspectorBox = box;
            try { ProjectChanged(); }
            finally { _committingInspectorBox = null; }
        }

        switch (box.Name)
        {
            // Segment
            case nameof(SegLength) when seg != null && Int(out int v) && v > 0 && v != seg.Length:
            {
                if (seg.IsBlank)
                    Apply("Change blank clip length", () => Edits.SetBlankClipLength(seg, v));
                else
                {
                    int newOut = Edits.SegmentOutForLength(_project, seg, v);
                    if (newOut != seg.Out) Apply("Change segment length", () => seg.Out = newOut);
                    else RefreshInspectorAfterCommit(box);
                }
                break;
            }
            case nameof(SegBlankColor) when seg is { IsBlank: true } && Color(out int c) && c != seg.BlankColor:
                Apply("Change blank clip colour", () => seg.BlankColor = c);
                break;
            case nameof(SegIn) when seg != null && Int(out int v) && v != seg.In:
                Apply(seg.IsGroup ? "Trim group output" : "Change in point",
                    () => seg.In = Math.Min(v, seg.IsGroup ? Math.Min(seg.Out, Edits.GroupContentLength(_project, seg) - 1) : seg.Out));
                break;
            case nameof(SegOut) when seg != null && Int(out int v) && v != seg.Out:
            {
                int newOut = Edits.ClampSegmentOut(_project, seg, v);
                if (newOut != seg.Out)
                    Apply(seg.IsGroup ? "Trim group output" : "Change out point", () => seg.Out = newOut);
                else RefreshInspectorAfterCommit(box);
                break;
            }
            case nameof(SegLabel) when seg != null && text != (seg.Label ?? ""):
                if (seg.IsGroup && !Edits.ValidateGroupLabel(_project, seg, text, out string? labelError))
                {
                    _showingInspectorError = true;
                    try
                    {
                        RefreshInspectorAfterCommit(box);
                        MessageBox.Show(Window.GetWindow(this), labelError + "\n\nThe group label has been reverted.",
                            "Invalid group label", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    finally { _showingInspectorError = false; }
                    break;
                }
                Apply("Change label", () => seg.Label = text.Length == 0 ? null : text);
                break;
            case nameof(SegVolume) when seg != null && Number(out double v) && v != seg.Volume:
                Apply("Change segment volume", () => seg.Volume = v);
                break;
            case nameof(SegSpeed) when seg != null && Number(out double v) && v > 0 && Math.Abs(v - seg.Speed) > 1e-9:
            {
                var trial = new Segment { In = seg.In, Out = seg.Out, Speed = Math.Clamp(v, 0.001, 1000) };
                if (trial.Length < 1)
                {
                    SetStatus($"Speed {Num(v)} is too fast for a {seg.SourceLength}-frame segment (no frames left).");
                    RefreshInspectorAfterCommit(box);
                    break;
                }
                Apply("Change speed", () => seg.Speed = trial.Speed);
                break;
            }
            case nameof(SegLoops) when seg != null && Int(out int v) && v >= 1 && Math.Min(v, 100_000) != seg.Loops:
                Apply("Change loop", () => seg.Loops = Math.Min(v, 100_000));
                break;
            case nameof(SegCropLeft) or nameof(SegCropTop) or nameof(SegCropRight) or nameof(SegCropBottom)
                when seg != null && CropValue(out int v):
            {
                var c = seg.Crop ?? new CropRect();
                var nc = box.Name switch
                {
                    nameof(SegCropLeft) => c with { Left = v },
                    nameof(SegCropTop) => c with { Top = v },
                    nameof(SegCropRight) => c with { Right = v },
                    _ => c with { Bottom = v },
                };
                if (nc == c) { RefreshInspectorAfterCommit(box); break; }
                Apply("Change crop", () => seg.Crop = nc.IsEmpty ? null : nc);
                break;
            }
            case nameof(TransFrames) when seg?.TransitionOut != null && Int(out int v) && v != seg.TransitionOut.Frames:
                Apply("Change transition length", () => seg.TransitionOut!.Frames = Math.Max(1, v));
                break;
            case nameof(TransColor) when seg?.TransitionOut != null && Color(out int c) && c != seg.TransitionOut.Color:
                Apply("Change transition colour", () => seg.TransitionOut!.Color = c);
                break;

            // Overlay
            case nameof(OverlayStart) when ovl != null && Int(out int v) && v != ovl.Start:
                Apply("Move overlay", () => ovl.Start = v);
                break;
            case nameof(OverlayLength) when ovl != null && Int(out int v) && v > 0 && v != ovl.Length:
                Apply("Change overlay length", () => ovl.Length = Math.Min(v, Edits.OverlayMaxLength(_project, ovl)));
                break;
            case nameof(OverlayIn) when ovl != null && Edits.OverlayHasSource(_project, ovl) && Int(out int v) && v != ovl.In:
                Apply("Change overlay in point", () => Edits.SetOverlayIn(_project, ovl, v));
                break;
            case nameof(OverlayOpacity) when ovl != null && Unit(out double v) && Math.Abs(v - ovl.Opacity) > 1e-9:
                Apply("Change overlay opacity", () => ovl.Opacity = v);
                break;
            // On an animated overlay X/Y are the position at the playhead and a change is a keyframe.
            case nameof(OverlayX) or nameof(OverlayY) when ovl != null && SignedInt(out int v)
                && ovl.PositionAt(MotionShownFrame(ovl)) is var (cx, cy) && v != (box.Name == nameof(OverlayX) ? cx : cy):
                _committingInspectorBox = box;
                try
                {
                    if (!MoveSelectedMotion(ovl, box.Name == nameof(OverlayX) ? v : cx, box.Name == nameof(OverlayY) ? v : cy, "Move overlay"))
                        RefreshInspectorAfterCommit(box);
                }
                finally { _committingInspectorBox = null; }
                break;
            case nameof(OverlayWidth) when ovl != null && OptInt(out int? v) && v != ovl.Width:
                Apply("Resize overlay", () => ovl.Width = v);
                break;
            case nameof(OverlayHeight) when ovl != null && OptInt(out int? v) && v != ovl.Height:
                Apply("Resize overlay", () => ovl.Height = v);
                break;
            case nameof(OverlayColor) when ovl != null && ovl.Kind == OverlayKind.Box && Color(out int c) && c != ovl.BoxColor:
                Apply("Change box colour", () => ovl.BoxColor = c);
                break;
            case nameof(OverlayStrength) when ovl != null && ovl.Kind == OverlayKind.Blur && Int(out int v) && Math.Clamp(v, 2, 100) != ovl.BlurStrength:
                Apply("Change blur strength", () => ovl.BlurStrength = Math.Clamp(v, 2, 100));
                break;
            case nameof(OverlayLabel) when ovl != null && text != (ovl.Label ?? ""):
                Apply("Change label", () => ovl.Label = text.Length == 0 ? null : text);
                break;
            case nameof(OverlayKeyColor) when ovl != null && Color(out int c) && c != ovl.KeyColor:
                Apply("Change colour key", () => ovl.KeyColor = c);
                break;
            case nameof(OverlayKeyTolerance) when ovl != null && Int(out int v) && Math.Clamp(v, 0, 255) != ovl.KeyTolerance:
                Apply("Change colour key tolerance", () => ovl.KeyTolerance = Math.Clamp(v, 0, 255));
                break;
            case nameof(OverlayFadeIn) when ovl != null && Int(out int v) && v != ovl.FadeIn:
                Apply("Change overlay fade", () => ovl.FadeIn = v);
                break;
            case nameof(OverlayFadeOut) when ovl != null && Int(out int v) && v != ovl.FadeOut:
                Apply("Change overlay fade", () => ovl.FadeOut = v);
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
            case nameof(TextOpacity) when txt != null && Unit(out double v) && Math.Abs(v - txt.Opacity) > 1e-9:
                Apply("Change text opacity", () => txt.Opacity = v);
                break;
            case nameof(TextX) when txt is { IsAnimated: true } && Number(out double v):
                MoveSelectedMotion(txt, (int)Math.Round(v), txt.PositionAt(MotionShownFrame(txt)).Y, "Move text");
                break;
            case nameof(TextY) when txt is { IsAnimated: true } && Number(out double v):
                MoveSelectedMotion(txt, txt.PositionAt(MotionShownFrame(txt)).X, (int)Math.Round(v), "Move text");
                break;
            case nameof(TextX) when txt is { IsAnimated: false } && OptNumber(out double? v) && v != txt.X:
                Apply("Change text position", () => txt.X = v);
                break;
            case nameof(TextY) when txt is { IsAnimated: false } && OptNumber(out double? v) && v != txt.Y:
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
                Apply("Change audio in point", () => Edits.SetAudioIn(_project, clip, v));
                break;
            case nameof(AudioLength) when clip != null && Int(out int v) && v > 0 && v != clip.Length:
                Apply("Change audio length", () => Edits.SetAudioLength(_project, clip, v));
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
            case nameof(FadeInColorBox) when Color(out int c) && c != tl.FadeInColor:
                Apply("Change fade-in colour", () => tl.FadeInColor = c);
                break;
            case nameof(FadeOutColorBox) when Color(out int c) && c != tl.FadeOutColor:
                Apply("Change fade-out colour", () => tl.FadeOutColor = c);
                break;
            default:
                // Invalid or unchanged: show the current value again. Enter refreshes and
                // moves focus to the timeline; leaving the box must not steal the click from
                // the control the user just moved to, so only refresh in place there.
                if (Keyboard.IsKeyDown(Key.Enter))
                {
                    box.Text = "";
                    RefreshInspectorForce();
                }
                else if (!box.IsKeyboardFocused)
                {
                    RefreshInspector();
                }
                break;
        }
    }

    private static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>
    /// Re-displays model values after a rejected/unchanged commit. Only a still-focused field
    /// (Enter) may lose focus: clearing it during a focus-loss commit steals the click from
    /// the control the user just moved to.
    /// </summary>
    private void RefreshInspectorAfterCommit(TextBox box)
    {
        if (box.IsKeyboardFocused) RefreshInspectorForce();
        else RefreshInspector();
    }

    private void RefreshInspectorForce()
    {
        // Focus the timeline rather than clearing focus: with no focused element the window's
        // PreviewKeyDown never fires, so every shortcut died after an Enter commit.
        FocusTimeline();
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

    private void OnOverlayModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingInspector || SelectedOverlay is not { } o || OverlayModeBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var mode = Enum.Parse<OverlayMode>(tag);
        if (mode == o.Mode) return;
        Checkpoint("Change blend mode");
        o.Mode = mode;
        ProjectChanged();
    }

    private void OnOverlayMaskChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingInspector || SelectedOverlay is not { } o || OverlayMaskBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        var mask = Enum.Parse<OverlayMask>(tag);
        if (mask == o.Mask) return;
        Checkpoint("Change overlay mask");
        o.Mask = mask;
        // A mask clip needs a source: start from the overlay's own media, else the first picture.
        if (mask == OverlayMask.MaskClip && _project.FindMedia(o.MaskMediaId ?? "") == null)
            o.MaskMediaId = _project.FindMedia(o.MediaId)?.Id
                            ?? _project.Media.FirstOrDefault(m => m.Kind != MediaKind.Audio)?.Id;
        ProjectChanged();
    }

    private void OnOverlayMaskMediaChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshingInspector || SelectedOverlay is not { } o || OverlayMaskMediaBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        string? id = tag.Length == 0 ? null : tag;
        if (id == o.MaskMediaId) return;
        Checkpoint("Change mask media");
        o.MaskMediaId = id;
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
