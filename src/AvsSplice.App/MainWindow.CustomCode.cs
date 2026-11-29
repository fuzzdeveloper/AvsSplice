using System.Windows;
using System.Windows.Input;
using AvsSplice.App.Dialogs;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>
/// Project opening code and per-item custom AviSynth code: the inspector/dialog entry points and
/// the Apply/OK/Cancel contract. Generation itself lives in ScriptGenerator.
/// </summary>
public partial class MainWindow
{
    private enum CodeTargetKind { Segment, Overlay, Text, Audio }

    private readonly record struct CodeTarget(CodeTargetKind Kind, object Item);

    /// <summary>The single selected timeline item whose code can be edited, or null.</summary>
    private CodeTarget? SelectedCodeTarget
    {
        get
        {
            if (SimpleMode || (Timeline.MultiSelectMode && Timeline.MultiSelection.Count > 0)) return null;
            if (SelectedSegment is { } seg) return new CodeTarget(CodeTargetKind.Segment, seg);
            if (SelectedOverlay is { } overlay) return new CodeTarget(CodeTargetKind.Overlay, overlay);
            if (SelectedText is { } text) return new CodeTarget(CodeTargetKind.Text, text);
            if (SelectedAudio is { } audio) return new CodeTarget(CodeTargetKind.Audio, audio);
            return null;
        }
    }

    private static string GetCustomCode(CodeTarget target) => target.Kind switch
    {
        CodeTargetKind.Segment => ((Segment)target.Item).CustomCode,
        CodeTargetKind.Overlay => ((OverlayItem)target.Item).CustomCode,
        CodeTargetKind.Text => ((TextItem)target.Item).CustomCode,
        CodeTargetKind.Audio => ((AudioClip)target.Item).CustomCode,
        _ => "",
    };

    private static void SetCustomCode(CodeTarget target, string code)
    {
        switch (target.Kind)
        {
            case CodeTargetKind.Segment: ((Segment)target.Item).CustomCode = code; break;
            case CodeTargetKind.Overlay: ((OverlayItem)target.Item).CustomCode = code; break;
            case CodeTargetKind.Text: ((TextItem)target.Item).CustomCode = code; break;
            case CodeTargetKind.Audio: ((AudioClip)target.Item).CustomCode = code; break;
        }
    }

    /// <summary>Refreshes the per-item code panel and the project-wide inspector buttons.</summary>
    private void RefreshCustomCodePanel()
    {
        ProjectWideButtons.Visibility = CurrentGroup == null ? Visibility.Visible : Visibility.Collapsed;

        var target = SelectedCodeTarget;
        CustomCodeGroup.Visibility = target != null ? Visibility.Visible : Visibility.Collapsed;
        if (target == null) return;
        string code = GetCustomCode(target.Value);
        CustomCodeStatus.Text = CodeSummary(code);
    }

    private static string CodeSummary(string code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "No code for this item.";
        int lines = code.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Length;
        return lines == 1 ? "1 line of code." : $"{lines} lines of code.";
    }

    private void OnProjectOpeningCode(object sender, RoutedEventArgs e) => OpenProjectOpeningCode();

    private void OpenProjectOpeningCode()
    {
        // Commit pending inspector edits before the project changes.
        FocusManager.SetFocusedElement(this, Timeline);
        Keyboard.Focus(Timeline);
        const string hint =
            "Runs after the source decoder is loaded, and before generated helpers, media and timeline code. " +
            "Use it for extra LoadPlugin calls and helper functions. Relative paths resolve from the project folder. " +
            "It is project-wide and is also available inside group previews.";
        new CustomCodeDialog(this, "Project opening code", hint, _project.OpeningCode, text =>
        {
            if (text == _project.OpeningCode) return;
            Checkpoint("Change opening code");
            _project.OpeningCode = text;
            ProjectChanged();
            RegenerateTimeline();
        }).ShowDialog();
    }

    private void OnEditItemCustomCode(object sender, RoutedEventArgs e)
    {
        if (SelectedCodeTarget is { } target) OpenItemCustomCode(target);
    }

    private void OpenItemCustomCode(CodeTarget target)
    {
        FocusManager.SetFocusedElement(this, Timeline);
        Keyboard.Focus(Timeline);
        var (title, hint) = DescribeCodeTarget(target);
        string initial = GetCustomCode(target);
        new CustomCodeDialog(this, title, hint, initial, text =>
        {
            if (text == GetCustomCode(target)) return;
            Checkpoint("Change custom code");
            SetCustomCode(target, text);
            ProjectChanged();
            RegenerateTimeline();
        }).ShowDialog();
    }

    private (string Title, string Hint) DescribeCodeTarget(CodeTarget target)
    {
        switch (target.Kind)
        {
            case CodeTargetKind.Segment:
            {
                var seg = (Segment)target.Item;
                string name = _project.ClipName(seg);
                string when = seg.IsGroup
                    ? "the group's complete composite, after its output trim and speed/loop processing, before the parent transition"
                    : "the prepared clip, after its trim, speed/loop and volume, before its transition into the next clip";
                return ($"Custom AviSynth code — {name}",
                    $"Runs on {when}. `last` is the clip; leave a clip as the result. Frame numbers start at 0 for the trimmed contribution. " +
                    "Relative paths resolve from the project folder.");
            }

            case CodeTargetKind.Overlay:
            {
                var o = (OverlayItem)target.Item;
                string name = o.Label is { Length: > 0 } label ? label
                    : o.Kind == OverlayKind.Box ? "box"
                    : o.Kind == OverlayKind.Blur ? "blur box"
                    : _project.FindMedia(o.MediaId)?.FileName ?? "overlay";
                string when = o.Kind == OverlayKind.Blur
                    ? "the blurred region after it is prepared, before it is placed"
                    : "the picture after its trim and resize (and after the selected input mask is placed in its alpha), before it is placed";
                return ($"Custom AviSynth code — {name}",
                    $"Runs on {when}. `last` is the picture; its returned alpha becomes the compositing mask. " +
                    "With Mask=None the input alpha is opaque, but the returned alpha is still used. " +
                    "Fades and opacity are applied after the code. Relative paths resolve from the project folder.");
            }

            case CodeTargetKind.Text:
            {
                var t = (TextItem)target.Item;
                string first = t.Text.Replace("\r", "").Split('\n')[0];
                if (first.Length > 40) first = first[..40] + "…";
                return ($"Custom AviSynth code — text \"{(first.Length > 0 ? first : "(empty)")}\"",
                    "Runs on this text item's isolated rendered picture, before it is composited over the video; it never filters the " +
                    "underlying video. `last` is the text picture with its coverage in the alpha channel; leave a clip as the result. " +
                    "Fades are applied after the code. Relative paths resolve from the project folder.");
            }

            default:
            {
                var a = (AudioClip)target.Item;
                string name = a.Label is { Length: > 0 } label ? label
                    : _project.FindMedia(a.MediaId)?.FileName ?? "audio clip";
                return ($"Custom AviSynth code — {name}",
                    "Runs on this audio item's trimmed contribution, before its volume, fades and main-track ducking, and before it is " +
                    "positioned and mixed. `last` is the audio contribution; leave a clip as the result. Relative paths resolve from the project folder.");
            }
        }
    }
}
