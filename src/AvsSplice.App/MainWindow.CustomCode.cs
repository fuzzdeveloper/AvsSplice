using System.Windows;
using System.Windows.Input;
using AvsSplice.App.Dialogs;
using AvsSplice.Core.Model;

namespace AvsSplice.App;

/// <summary>
/// Project custom code and per-item custom AviSynth code: the inspector/dialog entry points and
/// the Apply/OK/Cancel contract. Generation itself lives in ScriptGenerator.
/// </summary>
public partial class MainWindow
{
    private enum CodeTargetKind { Segment, Overlay, Text, Audio }

    private readonly record struct CodeTarget(CodeTargetKind Kind, object Item);

    /// <summary>Start (0) or end (1) block last shown in the project custom-code dialog.</summary>
    private int _projectCustomCodeSection;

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

    /// <summary>Refreshes the project-wide inspector buttons.</summary>
    private void RefreshCustomCodePanel()
    {
        ProjectWideButtons.Visibility = CurrentGroup == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnProjectCustomCode(object sender, RoutedEventArgs e) => OpenProjectCustomCode();

    private void OpenProjectCustomCode()
    {
        if (SimpleMode) return;

        // Commit pending inspector edits before the project changes.
        FocusManager.SetFocusedElement(this, Timeline);
        Keyboard.Focus(Timeline);
        const string startHint =
            "Runs after the source decoder and ProjectVideoSource/ProjectAudioSource helpers are loaded, and before media and timeline code. " +
            "Use it for extra LoadPlugin calls and helper functions. Relative paths resolve from the project folder. " +
            "It is project-wide and is also available inside group previews.";
        const string endHint =
            "Runs after all timeline code, right before the final return last. `last` is the finished timeline; " +
            "change it (or return a clip) for a final post-process. Relative paths resolve from the project folder. " +
            "It is project-wide but is not used inside group previews.";
        var dialog = new CustomCodeDialog(this, "Custom AviSynth code — Project", startHint, endHint,
            _project.CustomCodeStart, _project.CustomCodeEnd, _projectCustomCodeSection, (start, end) =>
        {
            if (start == _project.CustomCodeStart && end == _project.CustomCodeEnd) return;
            Checkpoint("Change project custom code");
            _project.CustomCodeStart = start;
            _project.CustomCodeEnd = end;
            ProjectChanged();
            RegenerateTimeline();
        });
        dialog.ShowDialog();
        _projectCustomCodeSection = dialog.SelectedSection;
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
                    "underlying video. `last` is a padded square picture with the alignment anchor at its centre and coverage in " +
                    "the alpha channel. Screen position and fades are applied afterwards, so rotations pivot around the text anchor. " +
                    "Leave a clip as the result; preserve alpha. Large blurs/zooms may need extra transparent padding. " +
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
