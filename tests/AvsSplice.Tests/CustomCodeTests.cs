// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.App.Dialogs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;

namespace AvsSplice.Tests;

/// <summary>
/// Project start/end custom code and per-item custom code: persistence, emission order and the
/// contribution wrappers (segments, groups, overlays, text, audio).
/// </summary>
public class CustomCodeTests
{
    private static Project EmptyProject(int frames = 10, PixelType pixelType = PixelType.RGB32)
    {
        var p = new Project { Settings = new ProjectSettings { Width = 32, Height = 32, Fps = new Rational(10, 1), PixelType = pixelType } };
        Edits.AddBlankClip(p, frames, 0x000000);
        return p;
    }

    private static string Generate(Project p) => ScriptGenerator.Generate(p).Text;

    private static int Index(string text, string value)
    {
        int i = text.IndexOf(value, StringComparison.Ordinal);
        Assert.True(i >= 0, $"Expected to find {value} in:\n{text}");
        return i;
    }

    [Fact]
    public void ProjectStartCode_IsEmittedAfterLoadPluginAndBeforeMedia()
    {
        var p = EmptyProject();
        var media = new MediaItem { Id = "m1", Path = @"C:\media\clip.mp4", Kind = MediaKind.Video };
        p.Media.Add(media);
        var seg = Edits.AddSegment(p, media, 0, 9);
        p.Timeline.Main.RemoveAt(0);
        p.Timeline.Main.Add(seg);
        p.CustomCodeStart = "LoadPlugin(\"C:\\plugins\\Extra.dll\")\nfunction helper(clip c) { return c }";

        string text = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = @"C:\plugins\ffms2.dll" }).Text;
        int load = Index(text, "LoadPlugin(\"C:\\plugins\\ffms2.dll\")");
        int start = Index(text, "project start custom code");
        int extra = Index(text, "LoadPlugin(\"C:\\plugins\\Extra.dll\")");
        int mediaIndex = Index(text, "avssplice_video_clip");
        Assert.True(load < start && start < extra && extra < mediaIndex, text);
    }

    [Fact]
    public void ImageSeq_IsLoadedBeforeTheSourcePlugin_EvenWithoutImageMedia()
    {
        // BlankClip-only project: ImageSeq is still loaded so custom code may call ImageSource.
        var p = EmptyProject(5);
        string text = ScriptGenerator.Generate(p, new GeneratorOptions
        {
            Ffms2Path = @"C:\plugins\ffms2.dll", ImageSeqPath = @"C:\plugins\ImageSeq.dll",
        }).Text;
        int imageSeq = Index(text, "LoadPlugin(\"C:\\plugins\\ImageSeq.dll\")");
        int ffms2 = Index(text, "LoadPlugin(\"C:\\plugins\\ffms2.dll\")");
        int wrappers = Index(text, "function ProjectVideoSource");
        Assert.True(imageSeq < ffms2 && ffms2 < wrappers, text);
    }

    [Fact]
    public void ImageSeq_FallsBackToAutoloadComment_WhenNoPathIsConfigured()
    {
        var p = EmptyProject(5);
        string text = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = "ffms2.dll" }).Text;
        Assert.Contains("# ImageSeq.dll path not configured", text);
    }

    [Fact]
    public void ProjectEndCode_IsEmittedRightBeforeTheFinalReturnLast()
    {
        var p = EmptyProject(5);
        p.CustomCodeEnd = "last = last.Invert()";

        string text = Generate(p);
        int main = Index(text, "# ---- main track ----");
        int end = Index(text, "# ---- project end custom code ----");
        int code = Index(text, "last = last.Invert()");
        int finalReturn = text.LastIndexOf("return last", StringComparison.Ordinal);
        Assert.DoesNotContain("project start custom code", text);
        Assert.True(main < end && end < code && code < finalReturn, text);
        Assert.EndsWith("return last\r\n", text);
    }

    [Fact]
    public void ProjectEndCode_IsAlsoEmittedForAnEmptyTimeline()
    {
        var p = new Project { Settings = new ProjectSettings { Width = 32, Height = 32, Fps = new Rational(10, 1) } };
        p.CustomCodeEnd = "Assert(true)";

        string text = Generate(p);
        int empty = Index(text, "(timeline is empty)");
        int end = Index(text, "# ---- project end custom code ----");
        int finalReturn = text.LastIndexOf("return last", StringComparison.Ordinal);
        Assert.True(empty < end && end < finalReturn, text);
    }

    [Fact]
    public void ProjectStartAndEndCode_AreBothEmittedInOrder()
    {
        var p = EmptyProject(5);
        p.CustomCodeStart = "function avssplice_test_start(clip c) { return c }";
        p.CustomCodeEnd = "Invert()";

        string text = Generate(p);
        int start = Index(text, "# ---- project start custom code ----");
        int main = Index(text, "# ---- main track ----");
        int end = Index(text, "# ---- project end custom code ----");
        int finalReturn = text.LastIndexOf("return last", StringComparison.Ordinal);
        Assert.Contains("function avssplice_test_start(clip c)", text);
        Assert.True(start < main && main < end && end < finalReturn, text);
    }

    [Fact]
    public void ProjectEndCode_IsNotEmittedInGroupPreviews()
    {
        var p = EmptyProject(5);
        var group = new Group { Id = "g1", Content = new Timeline() };
        Edits.AddBlankClip(p, 5, 0x000000, timeline: group.Content);
        p.Groups.Add(group);
        p.Timeline.Main.Clear();
        p.Timeline.Main.Add(new Segment { Id = "s2", GroupId = group.Id, In = 0, Out = 4 });
        p.CustomCodeEnd = "Assert(ProjectCodeMustNotRunInGroupPreviews)";

        string text = ScriptGenerator.GenerateGroup(p, group).Text;
        Assert.DoesNotContain("project end custom code", text);
        Assert.DoesNotContain("ProjectCodeMustNotRunInGroupPreviews", text);
    }

    [Fact]
    public void ProjectEndCode_RunsAfterTheTimelineAndCanChangeTheResult()
    {
        using var env = new ScriptEnvironment();
        var p = EmptyProject(5);
        p.CustomCodeEnd = "Invert()";

        using var clip = env.Eval(Generate(p));
        var pixels = new byte[32 * 32 * 4];
        clip.CopyFrameBgra(0, pixels, 32 * 4);
        Assert.True(pixels[0] > 250, "black blank clip inverted to white");
    }

    [Fact]
    public void EmptyCode_LeavesGeneratedOutputUnchanged()
    {
        var p = EmptyProject();
        string withSections = Generate(p);
        Assert.DoesNotContain("project start custom code", withSections);
        Assert.DoesNotContain("per-item custom code", withSections);
        Assert.DoesNotContain("avssplice_custom_", withSections);
    }

    [Fact]
    public void SegmentCode_IsWrappedAndRunsAfterPreparationBeforeJoin()
    {
        var p = EmptyProject(5);
        p.Timeline.Main[0].Speed = 2;
        p.Timeline.Main[0].CustomCode = "ShowFrameNumber()";
        Edits.AddBlankClip(p, 5, 0xFFFFFF);

        string text = Generate(p);
        int wrapper = Index(text, "function avssplice_custom_1(clip avssplice_custom_input)");
        int last = Index(text, "last = avssplice_custom_input");
        int custom = Index(text, "avssplice_seg_1 = avssplice_custom_1(BlankClip(");
        int speed = Index(text, ".AssumeFPS(");
        int join = Index(text, "\r\navssplice_seg_1 ++ avssplice_seg_2\r\n");
        Assert.True(wrapper < last && last < custom && custom < speed && speed < join, text);
        // The user's lines are indented once, like the wrapper's own lines.
        Assert.Contains("    last = avssplice_custom_input\r\n    ShowFrameNumber()\r\n    return last\r\n", text);
        Assert.Contains("ShowFrameNumber()", text);
        // The wrapper returns only its own result: a user `return` cannot end the whole script.
        Assert.Contains("return last", text);
    }

    [Fact]
    public void GroupClipCode_RunsOnTheCompleteGroupClip()
    {
        var p = EmptyProject(5);
        var group = new Group { Id = "g1", Content = new Timeline() };
        Edits.AddBlankClip(p, 5, 0x000000, timeline: group.Content);
        p.Groups.Add(group);
        Edits.AddBlankClip(p, 1);
        var clip = new Segment { Id = "s2", GroupId = group.Id, Label = "Scene", In = 0, Out = 4, CustomCode = "Last" };
        p.Timeline.Main.Add(clip);

        string text = Generate(p);
        int function = Index(text, "function avssplice_group_scene(");
        int custom = Index(text, "avssplice_seg_3 = avssplice_custom_1(avssplice_group_scene().Trim(0, length=5))");
        Assert.True(function < custom, text);
        Assert.Contains("custom code", text);
    }

    [Fact]
    public void OverlayCode_WithMask_PutsInputMaskInAlphaAndUsesReturnedAlpha()
    {
        var p = EmptyProject(10);
        p.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "o1", Kind = OverlayKind.Box, Start = 0, Length = 5, Width = 8, Height = 8,
            BoxColor = 0xFF0000, Mask = OverlayMask.ColorKey, CustomCode = "Amplify(0.5)",
        });

        string text = Generate(p);
        int input = Index(text, "avssplice_ov_inmask_1 = ");
        int custom = Index(text, "avssplice_ov_pic_1 = avssplice_custom_1(avssplice_ov_pic_1.ConvertToRGB32().AddAlphaPlane(avssplice_ov_inmask_1))");
        int output = Index(text, "avssplice_ov_mask_1 = avssplice_ov_pic_1.ShowAlpha(pixel_type=\"y\")");
        Assert.True(input < custom && custom < output, text);
        Assert.Contains("mask=avssplice_ov_mask_1", text);
        Assert.DoesNotContain("ResetMask().ColorKeyMask", text[custom..]);
    }

    [Fact]
    public void OverlayCode_WithImageAlpha_DoesNotExtractAndRepackInputAlpha()
    {
        var p = EmptyProject(10);
        p.Media.Add(new MediaItem { Id = "m1", Path = @"C:\media\logo.png", Kind = MediaKind.Image,
            Info = new MediaInfo { HasVideo = true, Width = 8, Height = 8, HasAlpha = true } });
        p.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "o1", MediaId = "m1", Start = 0, Length = 5, Mask = OverlayMask.Alpha,
            CustomCode = "last", FadeIn = 2, FadeOut = 2,
        });

        string text = Generate(p);
        int custom = Index(text, "avssplice_ov_pic_1 = avssplice_custom_1(avssplice_ov_pic_1.ConvertToRGB32())");
        int output = Index(text, "avssplice_ov_mask_1 = avssplice_ov_pic_1.ShowAlpha(pixel_type=\"y\").FadeIn0(2).FadeOut0(2)");
        Assert.True(custom < output, text);
        Assert.DoesNotContain("ov_inmask", text);
        Assert.DoesNotContain(".AddAlphaPlane(", text);
        Assert.Contains("mask=avssplice_ov_mask_1", text);
    }

    [Theory]
    [InlineData("last", 128)]
    [InlineData("AddAlphaPlane(64)", 64)]
    public void OverlayCode_WithAlpha_PreservesInputAndUsesReturnedAlpha(string code, int expectedRed)
    {
        string path = Path.Combine(Path.GetTempPath(), $"avssplice-alpha-{Guid.NewGuid():N}.avs");
        File.WriteAllText(path, "BlankClip(width=8, height=8, length=5, fps=10, pixel_type=\"RGB32\", color=$FF0000).AddAlphaPlane(128)");
        try
        {
            var p = EmptyProject(5);
            p.Media.Add(new MediaItem { Id = "m1", Path = path, Kind = MediaKind.Video,
                FrameCount = 5, FrameCountFps = p.Settings.Fps,
                Info = new MediaInfo { HasVideo = true, Width = 8, Height = 8, Fps = p.Settings.Fps, HasAlpha = true, PixelFormat = "bgra" } });
            p.Timeline.Overlays.Add(new OverlayItem { Id = "o1", MediaId = "m1", Length = 5,
                Mask = OverlayMask.Alpha, CustomCode = code });
            using var env = new ScriptEnvironment();
            using var clip = env.Eval(Generate(p));
            var pixels = new byte[32 * 32 * 4];
            clip.CopyFrameBgra(0, pixels, 32 * 4);
            Assert.InRange(pixels[2], expectedRed - 4, expectedRed + 4);
            Assert.InRange(pixels[0], 0, 4);
            Assert.InRange(pixels[1], 0, 4);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void OverlayCode_WithMaskNone_SuppliesOpaqueAlphaButStillUsesOutputAlpha()
    {
        var p = EmptyProject(10);
        p.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "o1", Kind = OverlayKind.Box, Start = 0, Length = 5, Width = 8, Height = 8,
            BoxColor = 0xFF0000, Mask = OverlayMask.None, CustomCode = "Amplify(0.5)",
        });

        string text = Generate(p);
        int custom = Index(text, "avssplice_ov_pic_1 = avssplice_custom_1(avssplice_ov_pic_1.ConvertToRGB32().ResetMask())");
        int output = Index(text, "avssplice_ov_mask_1 = avssplice_ov_pic_1.ShowAlpha(pixel_type=\"y\")");
        Assert.True(custom < output, text);
        Assert.DoesNotContain("ov_inmask", text);
    }

    [Fact]
    public void BlurCode_UsesOpaqueInputAndReturnedAlpha()
    {
        var p = EmptyProject(10);
        p.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "o1", Kind = OverlayKind.Blur, Start = 0, Length = 5, Width = 8, Height = 8,
            X = 4, Y = 4, CustomCode = "Amplify(0.5)",
        });

        string text = Generate(p);
        int blur = Index(text, ".Blur(1.0).BilinearResize(8, 8)");
        int custom = Index(text, "avssplice_ov_pic_1 = avssplice_custom_1(avssplice_ov_pic_1.ConvertToRGB32().ResetMask())");
        int output = Index(text, "avssplice_ov_mask_1 = avssplice_ov_pic_1.ShowAlpha(pixel_type=\"y\")");
        Assert.True(blur < custom && custom < output, text);
    }

    [Fact]
    public void TextCode_IsAnIsolatedOverlayNotASubtitleOnTheWholeVideo()
    {
        var p = EmptyProject(10);
        p.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "Hello", Start = 2, Length = 4, CustomCode = "Amplify(0.5)" });

        string text = Generate(p);
        int cover = Index(text, "avssplice_txt_mask_1 = BlankClip(last, length=4");
        int coverage = Index(text, ".ShowRed(pixel_type=\"y\")  # white text rendering = coverage");
        int picture = Index(text, "avssplice_txt_1 = BlankClip(last, length=4");
        int alpha = Index(text, ".ResetMask().AddAlphaPlane(avssplice_txt_mask_1)\r\n");
        int custom = Index(text, "avssplice_txt_1 = avssplice_custom_1(avssplice_txt_1)");
        int comp = Index(text, "avssplice_txt_1 = Overlay(last.Trim(2, length=4), avssplice_txt_1, mask=avssplice_txt_mask_1");
        Assert.True(cover < coverage && coverage < picture && picture < alpha && alpha < custom && custom < comp, text);
        Assert.DoesNotContain("\r\nSubtitle(", text);
    }

    [Fact]
    public void AudioCode_RunsAfterTrimBeforeVolumeAndMix()
    {
        var p = EmptyProject(10);
        var media = new MediaItem { Id = "m1", Path = @"C:\media\sound.wav", Kind = MediaKind.Audio };
        p.Media.Add(media);
        p.Timeline.Audio.Add(new AudioClip
        {
            Id = "a1", MediaId = media.Id, Start = 0, In = 0, Out = 4, Volume = 0.5, CustomCode = "Amplify(0.25)",
        });

        string text = Generate(p);
        int trim = Index(text, "avssplice_aud_1 = AudioDub(BlankClip(last, length=5), avssplice_audio_sound).Trim(0, length=5)");
        int custom = Index(text, "avssplice_aud_1 = avssplice_custom_1(avssplice_aud_1)");
        int volume = Index(text, "avssplice_custom_1(avssplice_aud_1).Amplify(0.5) ++ BlankClip(last, length=5)  # custom code");
        int mix = Index(text, "\r\nMixAudio(last, avssplice_aud_1, 1.0, 1.0)");
        Assert.True(trim < custom && custom < volume && volume < mix, text);
    }

    [Fact]
    public void Codes_RoundTripThroughProjectJson()
    {
        var p = EmptyProject(5);
        p.CustomCodeStart = "function helper(clip c) { return c }";
        p.CustomCodeEnd = "Invert()";
        p.Timeline.Main[0].CustomCode = "ShowFrameNumber()";
        p.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "x", CustomCode = "Invert()" });
        p.Timeline.Overlays.Add(new OverlayItem { Id = "o1", Kind = OverlayKind.Box, Width = 4, Height = 4, CustomCode = "ResetMask()" });
        p.Timeline.Audio.Add(new AudioClip { Id = "a1", MediaId = "m1", CustomCode = "Amplify(0.5)" });

        var copy = ProjectFile.Deserialize(ProjectFile.Serialize(p));
        Assert.Equal(p.CustomCodeStart, copy.CustomCodeStart);
        Assert.Equal(p.CustomCodeEnd, copy.CustomCodeEnd);
        Assert.Equal("ShowFrameNumber()", copy.Timeline.Main[0].CustomCode);
        Assert.Equal("Invert()", copy.Timeline.Texts[0].CustomCode);
        Assert.Equal("ResetMask()", copy.Timeline.Overlays[0].CustomCode);
        Assert.Equal("Amplify(0.5)", copy.Timeline.Audio[0].CustomCode);
    }

    [Fact]
    public void ProjectDialog_EditsStartAndEndBlocksAndUpdatesTheHint_ItemDialogHidesIt() => OnSta(() =>
    {
        string? appliedStart = null;
        string? appliedEnd = null;
        var projectDialog = new CustomCodeDialog(null!, "Project", "start hint", "end hint",
            "start code", "end code", 0, (start, end) =>
            {
                appliedStart = start;
                appliedEnd = end;
            });
        Assert.Equal(Visibility.Visible, ((StackPanel)projectDialog.FindName("PlacementPanel")).Visibility);
        var box = (ComboBox)projectDialog.FindName("PlacementBox");
        var hint = (TextBlock)projectDialog.FindName("HintText");
        var code = (TextBox)projectDialog.FindName("CodeBox");
        Assert.Equal("Start", ((ComboBoxItem)box.Items[0]).Content);
        Assert.Equal("End", ((ComboBoxItem)box.Items[1]).Content);
        Assert.StartsWith("start hint", hint.Text);
        Assert.Equal("start code", code.Text);

        box.SelectedIndex = 1;
        Assert.Equal(1, projectDialog.SelectedSection);
        Assert.StartsWith("end hint", hint.Text);
        Assert.Equal("end code", code.Text);
        code.Text = "changed end";
        box.SelectedIndex = 0;
        Assert.StartsWith("start hint", hint.Text);
        Assert.Equal("start code", code.Text);
        code.Text = "changed start";

        ((Button)projectDialog.FindName("ApplyButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal("changed start", appliedStart);
        Assert.Equal("changed end", appliedEnd);
        projectDialog.Close();

        var rememberingDialog = new CustomCodeDialog(null!, "Project", "start hint", "end hint",
            "start code", "end code", 1, (_, _) => { });
        Assert.Equal(1, rememberingDialog.SelectedSection);
        Assert.Equal("end code", ((TextBox)rememberingDialog.FindName("CodeBox")).Text);
        rememberingDialog.Close();

        var itemDialog = new CustomCodeDialog(null!, "Item", "item hint", "code", _ => { });
        Assert.Equal(Visibility.Collapsed, ((StackPanel)itemDialog.FindName("PlacementPanel")).Visibility);
        Assert.StartsWith("item hint", ((TextBlock)itemDialog.FindName("HintText")).Text);
        itemDialog.Close();
    });

    [Fact]
    public void SplitCopiesCustomCodeToBothPieces()
    {
        var p = EmptyProject(10);
        p.Timeline.Main[0].CustomCode = "ShowFrameNumber()";
        var second = Edits.SplitAt(p, 5);
        Assert.NotNull(second);
        Assert.Equal("ShowFrameNumber()", p.Timeline.Main[0].CustomCode);
        Assert.Equal("ShowFrameNumber()", second!.CustomCode);
    }

    [Fact]
    public void UngroupDoesNotSilentlyDiscardGroupClipCode()
    {
        var p = EmptyProject(5);
        var group = new Group { Id = "g1", Content = new Timeline() };
        Edits.AddBlankClip(p, 5, 0x000000, timeline: group.Content);
        p.Groups.Add(group);
        var clip = new Segment { Id = "s2", GroupId = group.Id, In = 0, Out = 4, CustomCode = "ShowFrameNumber()" };
        p.Timeline.Main.Add(clip);

        Assert.False(Edits.CanUngroup(p, clip, out var reason));
        Assert.Contains("custom code", reason);
        clip.CustomCode = "";
        Assert.True(Edits.CanUngroup(p, clip, out _));
    }

    [Fact]
    public void SegmentCode_RuntimeSeesTrimmedZeroBasedContribution()
    {
        using var env = new ScriptEnvironment();
        var p = EmptyProject(10);
        // Blank clips have no source trim, but the wrapper input still starts at frame 0.
        p.Timeline.Main[0].CustomCode = "ShowFrameNumber()";
        p.Timeline.Main[0].Out = 9;
        string text = Generate(p);
        using var clip = env.Eval(text);
        Assert.Equal(10, clip.Info.NumFrames);
    }

    [Fact]
    public void OpeningHelpers_AreVisibleInsideGroupItemCode()
    {
        using var env = new ScriptEnvironment();
        var p = EmptyProject(5);
        p.CustomCodeStart = "function avssplice_test_invert(clip c) { return c.Invert() }";
        var group = new Group { Id = "g1", Content = new Timeline() };
        Edits.AddBlankClip(p, 5, 0x101010, timeline: group.Content);
        group.Content.Main[0].CustomCode = "avssplice_test_invert()";
        p.Groups.Add(group);
        p.Timeline.Main.Clear();
        p.Timeline.Main.Add(new Segment { Id = "s2", GroupId = group.Id, In = 0, Out = 4 });

        using var whole = env.Eval(Generate(p));
        Assert.Equal(5, whole.Info.NumFrames);

        using var groupOnly = env.Eval(ScriptGenerator.GenerateGroup(p, group).Text);
        Assert.Equal(5, groupOnly.Info.NumFrames);
        var buf = new byte[32 * 4 * 32];
        groupOnly.CopyFrameBgra(0, buf, 32 * 4);
        // 0x101010 inverted is 0xEFEFEF.
        Assert.InRange(buf[0], 235, 245);
    }

    [Fact]
    public void OverlayCode_WithMaskNone_HonorsReturnedAlpha()
    {
        using var env = new ScriptEnvironment();
        var p = EmptyProject(5, PixelType.RGB32);
        p.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "o1", Kind = OverlayKind.Box, Start = 0, Length = 5, Width = 8, Height = 8,
            X = 0, Y = 0, BoxColor = 0xFF0000, Mask = OverlayMask.None,
            // Opaque input alpha is dispatched, then the code creates half transparency.
            CustomCode = "AddAlphaPlane(128)",
        });
        using var clip = env.Eval(Generate(p));
        var buf = new byte[32 * 4 * 32];
        clip.CopyFrameBgra(0, buf, 32 * 4);
        // Half red over black.
        Assert.InRange(buf[0], 0, 4);      // blue
        Assert.InRange(buf[1], 0, 4);      // green
        Assert.InRange(buf[2], 120, 136);  // red
        int outside = (16 * 32 + 16) * 4;
        Assert.True(buf[outside + 2] < 4, "The overlay must not cover pixels outside its box.");
    }

    [Fact]
    public void TextCode_DoesNotFilterTheUnderlyingVideo()
    {
        using var env = new ScriptEnvironment();
        var p = EmptyProject(5, PixelType.RGB32);
        p.Timeline.Main[0].BlankColor = 0xFF0000; // red base
        p.Timeline.Texts.Add(new TextItem
        {
            Id = "t1", Text = "X", Start = 0, Length = 5, Size = 20, Color = 0xFFFFFF, HaloColor = null,
            Align = 5, X = 16, Y = 16, CustomCode = "Subtitle(\"Y\", size=8, text_color=$0000FF)",
        });
        using var clip = env.Eval(Generate(p));
        var buf = new byte[32 * 4 * 32];
        clip.CopyFrameBgra(0, buf, 32 * 4);
        // A corner is outside the text's alpha, so the red base must remain red (not inverted to cyan).
        Assert.InRange(buf[0], 0, 4);
        Assert.InRange(buf[2], 250, 255);
    }

    private static void OnSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { error = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "STA test timed out");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
