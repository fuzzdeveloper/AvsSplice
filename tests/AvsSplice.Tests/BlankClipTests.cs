// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class BlankClipTests
{
    [Fact]
    public void Add_DefaultsToBlackAndStillImageDuration_AndInsertsWithoutMedia()
    {
        var p = new Project();
        var first = Edits.AddBlankClip(p);
        var last = Edits.AddBlankClip(p, length: 10, color: 0xFFFFFF);
        var middle = Edits.AddBlankClip(p, length: 20, index: 1);
        Assert.Equal(new[] { first, middle, last }, p.Timeline.Main);
        Assert.Empty(p.Media);
        Assert.True(first.IsBlank);
        Assert.Equal(0, first.BlankColor);
        Assert.Equal(p.Settings.DefaultImageFrames, first.Length);
        Assert.Equal(0, first.In);
        Assert.Equal(0xFFFFFF, last.BlankColor);
        Assert.Equal(3, p.Timeline.Main.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void BlankClipIsNamedDistinctlyFromAnEmptyGroup()
    {
        var p = new Project();
        var blank = Edits.AddBlankClip(p, length: 30);
        var group = new Group { Id = "g1" };
        p.Groups.Add(group);
        var groupClip = new Segment { GroupId = group.Id, Out = 29 };
        p.Timeline.Main.Add(groupClip);
        Assert.Equal("Blank clip", p.ClipName(blank));
        Assert.Equal("Group", p.ClipName(groupClip));
        Assert.False(blank.IsGroup);
        Assert.False(groupClip.IsBlank);
        Assert.Contains(ScriptGenerator.GenerateGroup(p, group).Errors, e => e.Text.Contains("has no video clips"));
        Assert.Contains("# seg 1: Blank clip", ScriptGenerator.Generate(p).Text);
        blank.Label = "Title card";
        Assert.Equal("Title card", p.ClipName(blank));
    }

    [Fact]
    public void SavedEmptyColorFieldStillLoadsAsABlankClip()
    {
        var p = ProjectFile.Deserialize("{\"timeline\":{\"main\":[{\"emptyColor\":1193046,\"out\":29}]}}");
        var blank = Assert.Single(p.Timeline.Main);
        Assert.True(blank.IsBlank);
        Assert.Equal(0x123456, blank.BlankColor);
        Assert.Equal(30, blank.Length);
        Assert.Equal("Blank clip", p.ClipName(blank));
    }

    [Fact]
    public void Length_IsEditableWithoutMediaLimit_AndRejectsInvalidValues()
    {
        var p = new Project();
        var seg = Edits.AddBlankClip(p, length: 10);
        Assert.True(Edits.SetBlankClipLength(seg, 900));
        Assert.Equal(900, seg.Length);
        Assert.Equal(899, seg.Out);
        Assert.False(Edits.SetBlankClipLength(seg, 0));
        Assert.False(Edits.SetBlankClipLength(seg, -1));
        Assert.False(Edits.SetBlankClipLength(seg, 900));
        Assert.False(Edits.SetBlankClipLength(new Segment { Out = 9 }, 100));
        Assert.True(Edits.SetBlankClipLength(seg, 1));
        Assert.Equal(1, seg.Length);
    }

    [Fact]
    public void SplitMoveAndFpsChange_PreserveColourAndDuration()
    {
        var p = new Project();
        var first = Edits.AddBlankClip(p, length: 90, color: 0x204060);
        var second = Edits.SplitAt(p, 30)!;
        Assert.NotNull(second);
        Assert.Equal(first.BlankColor, second.BlankColor);
        Assert.Equal(30, first.Length);
        Assert.Equal(60, second.Length);
        Assert.Equal(90, p.Timeline.LayoutMain().Length);
        Edits.Move(p, 1, 0);
        Assert.Same(second, p.Timeline.Main[0]);
        var settings = p.Settings.Clone();
        settings.Fps = new(60, 1);
        Edits.ApplySettings(p, settings);
        Assert.Equal(180, p.Timeline.LayoutMain().Length);
        Assert.All(p.Timeline.Main, s => Assert.Equal(0x204060, s.BlankColor));
        var generated = ScriptGenerator.Generate(p);
        Assert.Empty(generated.Errors);
        Assert.Equal(180, generated.FrameCount);
    }

    [Fact]
    public void JsonAndUndo_RetainBlankClipProperties_AndOldMediaSegmentsRemainMedia()
    {
        var p = new Project();
        var undo = new UndoHistory();
        undo.Checkpoint(p, "Add blank clip");
        var seg = Edits.AddBlankClip(p, length: 80, color: 0x102030);
        seg.Label = "Title screen";
        string json = ProjectFile.Serialize(p);
        Assert.Contains("\"emptyColor\":", json);
        Assert.DoesNotContain("\"blankColor\":", json);
        var restored = ProjectFile.Deserialize(json);
        Assert.Equal(0x102030, restored.Timeline.Main[0].BlankColor);
        Assert.Equal(80, restored.Timeline.Main[0].Length);
        Assert.Equal("Title screen", restored.Timeline.Main[0].Label);
        var undone = undo.Undo(p)!;
        Assert.Empty(undone.Timeline.Main);
        Assert.True(undo.Redo(undone)!.Timeline.Main[0].IsBlank);
        var old = ProjectFile.Deserialize("{\"timeline\":{\"main\":[{\"mediaId\":\"m1\",\"out\":9}]}}");
        Assert.False(old.Timeline.Main[0].IsBlank);
        Assert.Null(old.Timeline.Main[0].BlankColor);
    }

    [Fact]
    public void Generator_UsesProjectFormatAndSilentAudio_WithSelectedSourcePlugin()
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64, Fps = new(30000, 1001) } };
        Edits.AddBlankClip(p, length: 75, color: 0x204060);
        var g = ScriptGenerator.Generate(p, new() { Ffms2Path = "ffms2.dll" });
        Assert.Empty(g.Errors);
        Assert.Empty(g.Warnings);
        Assert.Equal(75, g.FrameCount);
        Assert.Contains("BlankClip(length=75, width=96, height=64, fps=30000, fps_denominator=1001", g.Text);
        Assert.Contains("audio_rate=48000, channels=2, sample_type=\"float\", color=$204060", g.Text);
        Assert.Contains("LoadPlugin(\"ffms2.dll\")", g.Text);
        Assert.Contains("function ProjectVideoSource", g.Text);
        Assert.DoesNotContain("= ProjectVideoSource(", g.Text);
    }

    [Fact]
    public void Generator_StillReportsMissingMedia_AndRejectsInvalidBlankColour()
    {
        var p = new Project();
        p.Timeline.Main.Add(new Segment { Id = "s1", MediaId = "missing", Out = 9 });
        Assert.Contains(ScriptGenerator.Generate(p).Errors, e => e.Text.Contains("missing media"));
        p.Timeline.Main.Clear();
        Edits.AddBlankClip(p).BlankColor = 0x1000000;
        Assert.Contains(ScriptGenerator.Generate(p).Errors, e => e.Text.Contains("invalid blank-clip colour"));
    }

    [Theory]
    [InlineData(PixelType.RGB32)]
    [InlineData(PixelType.YV12)]
    [InlineData(PixelType.YV16)]
    [InlineData(PixelType.YV24)]
    public void Runtime_ConcatenatesAndDissolves_WithCorrectFormatColourAndSilence(PixelType pixelType)
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64, PixelType = pixelType, Fps = new(30000, 1001) } };
        var first = Edits.AddBlankClip(p, length: 30);
        Edits.AddBlankClip(p, length: 30, color: 0xFFFFFF);
        first.TransitionOut = new() { Kind = TransitionKind.Dissolve, Frames = 5 };
        Edits.AddBlankClip(p, length: 10);
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Equal(65, g.FrameCount);
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        Assert.Equal(65, clip.Info.NumFrames);
        Assert.Equal(96, clip.Info.Width);
        Assert.Equal(64, clip.Info.Height);
        Assert.Equal(30000, (int)clip.Info.FpsNumerator);
        Assert.Equal(1001, (int)clip.Info.FpsDenominator);
        Assert.Equal(48000, clip.Info.AudioSamplesPerSecond);
        Assert.Equal(2, clip.Info.NChannels);
        Assert.True(clip.IsFloatAudio);
        var samples = new byte[100 * clip.BytesPerAudioFrame];
        clip.GetAudio(0, 100, samples);
        Assert.All(samples, value => Assert.Equal((byte)0, value));
        using var rgb = env.Invoke("ConvertToRGB32", clip, ("matrix", "Rec601"));
        var pixels = new byte[96 * 64 * 4];
        foreach (var (frame, value) in new[] { (0, 0), (40, 255), (64, 0) })
        {
            rgb.CopyFrameBgra(frame, pixels, 96 * 4);
            Assert.InRange((int)pixels[0], Math.Max(0, value - 1), Math.Min(255, value + 1));
            Assert.InRange((int)pixels[1], Math.Max(0, value - 1), Math.Min(255, value + 1));
            Assert.InRange((int)pixels[2], Math.Max(0, value - 1), Math.Min(255, value + 1));
        }
        rgb.CopyFrameBgra(27, pixels, 96 * 4);
        Assert.InRange((int)pixels[0], 1, 254); // inside the dissolve
    }

    [Fact]
    public void Runtime_BlankClipJoinsImportedVideo_AndPreservesItsAudio()
    {
        string path = Path.Combine(Path.GetTempPath(), $"AvsSpliceBlankClip-{Guid.NewGuid():N}.avs");
        try
        {
            File.WriteAllText(path, "AudioDub(BlankClip(length=30, width=96, height=64, fps=30, pixel_type=\"RGB32\", color=$FF0000), Tone(length=1, channels=2, samplerate=48000))");
            var p = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 } };
            var media = new MediaItem
            {
                Id = "m1", Path = path, Kind = MediaKind.Video, FrameCount = 30, FrameCountFps = Rational.Fps30,
                Info = new() { HasVideo = true, HasAudio = true, Width = 96, Height = 64,
                    Fps = Rational.Fps30, PixelFormat = "bgra", AudioRate = 48000, AudioChannels = 2 },
            };
            p.Media.Add(media);
            Edits.AddBlankClip(p, length: 10, color: 0x204060);
            Edits.AddSegment(p, media, 0, 29);
            Edits.AddBlankClip(p, length: 10);
            var g = ScriptGenerator.Generate(p);
            Assert.Empty(g.Errors);
            using var env = new ScriptEnvironment();
            using var clip = env.Eval(g.Text);
            Assert.Equal(50, clip.Info.NumFrames);
            var pixels = new byte[96 * 64 * 4];
            clip.CopyFrameBgra(0, pixels, 96 * 4);
            Assert.Equal(new byte[] { 0x60, 0x40, 0x20 }, pixels[..3]);
            clip.CopyFrameBgra(20, pixels, 96 * 4);
            Assert.Equal(new byte[] { 0, 0, 255 }, pixels[..3]);
            var samples = new byte[100 * clip.BytesPerAudioFrame];
            clip.GetAudio(0, 100, samples);
            Assert.All(samples, value => Assert.Equal((byte)0, value));
            clip.GetAudio(48000 / 2, 100, samples);
            Assert.Contains(samples, value => value != 0);
            clip.GetAudio(48000 * 45 / 30, 100, samples);
            Assert.All(samples, value => Assert.Equal((byte)0, value));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Runtime_TextRendersAboveBlankClip_OnlyDuringItsRange()
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 } };
        Edits.AddBlankClip(p, length: 30);
        var text = Edits.AddText(p, 5, 10, "Title");
        text.Size = 20;
        text.Align = 5;
        text.HaloColor = null;
        using var env = new ScriptEnvironment();
        using var clip = env.Eval(ScriptGenerator.Generate(p).Text);
        var before = new byte[96 * 64 * 4];
        var during = new byte[before.Length];
        var after = new byte[before.Length];
        clip.CopyFrameBgra(0, before, 96 * 4);
        clip.CopyFrameBgra(8, during, 96 * 4);
        clip.CopyFrameBgra(29, after, 96 * 4);
        Assert.Equal(before, after);
        Assert.False(before.SequenceEqual(during));
        Assert.Equal(30, clip.Info.NumFrames);
    }
}
