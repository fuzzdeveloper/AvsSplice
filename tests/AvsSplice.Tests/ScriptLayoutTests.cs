// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// The generated script is meant to be read: joins and splices are single statements that set
/// <c>last</c> implicitly, consecutive same-length dissolves share one call, long statements wrap
/// with <c>\</c> continuation lines and a lone segment is written without a variable. These tests
/// pin the layout and check at runtime that it renders exactly what the step-by-step form did.
/// </summary>
public class ScriptLayoutTests
{
    private static readonly int[] Colours = [0x200000, 0x002000, 0x000020, 0x404000, 0x004040, 0x400040];

    /// <summary>Six 20-frame empty clips: dissolve 5, cut, dissolve 5, dissolve 5, dissolve 3.</summary>
    private static Project MixedJoins()
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 } };
        foreach (int colour in Colours) Edits.AddEmptyClip(p, length: 20, color: colour);
        var main = p.Timeline.Main;
        main[0].TransitionOut = new() { Kind = TransitionKind.Dissolve, Frames = 5 };
        main[2].TransitionOut = new() { Kind = TransitionKind.Dissolve, Frames = 5 };
        main[3].TransitionOut = new() { Kind = TransitionKind.Dissolve, Frames = 5 };
        main[4].TransitionOut = new() { Kind = TransitionKind.Dissolve, Frames = 3 };
        return p;
    }

    [Fact]
    public void Joins_MergeDissolveRunsAndCutsIntoFewStatements()
    {
        var g = ScriptGenerator.Generate(MixedJoins());
        Assert.Empty(g.Errors);
        Assert.Contains(
            "\r\nDissolve(avssplice_seg_1, avssplice_seg_2, 5) ++ avssplice_seg_3\r\n" +
            "Dissolve(last, avssplice_seg_4, avssplice_seg_5, 5)\r\n" +
            "Dissolve(last, avssplice_seg_6, 3)\r\n", g.Text);
        Assert.DoesNotContain("last = ", g.Text);
        Assert.EndsWith("return last\r\n", g.Text);
    }

    /// <summary>Four 20-frame empty clips: FadeOut→Cut, Cut→FadeIn, FadeOut→FadeIn, then a cut.</summary>
    private static Project FadeJoins()
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 } };
        for (int i = 0; i < 4; i++) Edits.AddEmptyClip(p, length: 20, color: i * 0x101010);
        var main = p.Timeline.Main;
        main[0].TransitionOut = new() { Kind = TransitionKind.FadeOutCut, Frames = 5, Color = 0x123456 };
        main[1].TransitionOut = new() { Kind = TransitionKind.CutFadeIn, Frames = 4, Color = 0x654321 };
        main[2].TransitionOut = new() { Kind = TransitionKind.FadeInFadeOut, Frames = 3, Color = 0xABCDEF };
        return p;
    }

    [Fact]
    public void FadeTransitions_EmitOnlyTheirOwnSideAndKeepTheLength()
    {
        var p = FadeJoins();
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains("avssplice_seg_1.FadeOut0(5, color=$123456) ++ avssplice_seg_2 ++ avssplice_seg_3.FadeIn0(4, color=$654321)", g.Text);
        Assert.Contains("last.FadeOut0(3, color=$ABCDEF) ++ avssplice_seg_4.FadeIn0(3, color=$ABCDEF)", g.Text);
        // Fades never overlap, so the full concatenation length is kept.
        Assert.Equal(80, g.FrameCount);
        Assert.Equal(p.Timeline.LayoutMain().Length, g.FrameCount);
    }

    [Fact]
    public void GlobalFades_UseTheirOwnColours()
    {
        var p = FadeJoins();
        p.Timeline.FadeInFrames = 6;
        p.Timeline.FadeOutFrames = 7;
        p.Timeline.FadeInColor = 0x112233;
        p.Timeline.FadeOutColor = 0x445566;
        var g = ScriptGenerator.Generate(p);
        Assert.Contains("FadeIn0(6, color=$112233)", g.Text);
        Assert.Contains("FadeOut0(7, color=$445566)", g.Text);
    }

    [Fact]
    public void Runtime_MergedJoins_RenderTheSameFramesAsPairwiseJoins()
    {
        var p = MixedJoins();
        var g = ScriptGenerator.Generate(p);
        Assert.Equal(p.Timeline.LayoutMain().Length, g.FrameCount);

        // The same timeline joined one clip at a time, as the generator used to write it.
        string clips = string.Concat(Colours.Select((c, i) =>
            $"c{i + 1} = BlankClip(length=20, width=96, height=64, fps=30, fps_denominator=1, pixel_type=\"RGB32\", " +
            $"audio_rate=48000, channels=2, sample_type=\"float\", color=${c:X6})\r\n"));
        string reference = clips +
            "r = Dissolve(c1, c2, 5)\r\nr = r ++ c3\r\nr = Dissolve(r, c4, 5)\r\nr = Dissolve(r, c5, 5)\r\nr = Dissolve(r, c6, 3)\r\nreturn r\r\n";

        using var envA = new ScriptEnvironment();
        using var envB = new ScriptEnvironment();
        using var generated = envA.Eval(g.Text);
        using var expected = envB.Eval(reference);
        Assert.Equal(expected.Info.NumFrames, generated.Info.NumFrames);
        Assert.Equal(g.FrameCount, generated.Info.NumFrames);
        var a = new byte[96 * 64 * 4];
        var b = new byte[96 * 64 * 4];
        for (int f = 0; f < generated.Info.NumFrames; f++)
        {
            generated.CopyFrameBgra(f, a, 96 * 4);
            expected.CopyFrameBgra(f, b, 96 * 4);
            Assert.True(a.AsSpan().SequenceEqual(b), $"frame {f} differs");
        }
    }

    [Fact]
    public void Runtime_LongSplices_WrapOntoContinuationLinesAndStillEvaluate()
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 } };
        for (int i = 0; i < 9; i++) Edits.AddEmptyClip(p, length: 3 + i, color: i * 0x101010);
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains(" \\\r\n    ++ avssplice_seg_", g.Text);
        Assert.Contains("\r\navssplice_seg_1 ++ avssplice_seg_2 ++ ", g.Text);
        foreach (var line in g.Text.Split("\r\n").Where(l => l.Contains("++ avssplice_seg_")))
            Assert.True(line.Length <= 110, line);

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        Assert.Equal(Enumerable.Range(0, 9).Sum(i => 3 + i), clip.Info.NumFrames);
        var pixels = new byte[96 * 64 * 4];
        clip.CopyFrameBgra(clip.Info.NumFrames - 1, pixels, 96 * 4);
        Assert.Equal(new byte[] { 0x80, 0x80, 0x80 }, pixels[..3]);   // the last clip's colour
    }

    [Fact]
    public void SingleSegment_IsWrittenAsABareStatement()
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64 } };
        Edits.AddEmptyClip(p, length: 10, color: 0xFFFFFF);
        p.Timeline.Texts.Add(new TextItem { Id = "t1", Text = "Hi", Start = 0, Length = 10 });
        var g = ScriptGenerator.Generate(p);
        Assert.Empty(g.Errors);
        Assert.Contains("# ---- main track ----\r\nBlankClip(length=10, width=96, height=64", g.Text);
        Assert.Contains("color=$FFFFFF)  # seg 1: Empty clip [0..9]\r\n", g.Text);
        Assert.Contains("\r\nSubtitle(\"Hi\", first_frame=0, last_frame=9", g.Text);
        Assert.DoesNotContain("avssplice_seg_1", g.Text);
        Assert.DoesNotContain(".Trim(0, length=10)", g.Text);
        Assert.DoesNotContain("last = ", g.Text);

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        Assert.Equal(10, clip.Info.NumFrames);
    }

    [Fact]
    public void EmptyClipSplitHalf_UsesItsOwnLengthWithoutATrim()
    {
        var p = new Project { Settings = new() { Width = 96, Height = 64 } };
        var seg = Edits.AddEmptyClip(p, length: 30);
        seg.In = 10;                                   // the second half of a split: frames 10..29
        Edits.AddEmptyClip(p, length: 5);
        var g = ScriptGenerator.Generate(p);
        Assert.Contains("avssplice_seg_1 = BlankClip(length=20, ", g.Text);
        Assert.Equal(25, g.FrameCount);
    }

    [Fact]
    public void Runtime_MainTrackDucking_IsOneWrappedStatementWithoutAHelperVariable()
    {
        string path = Path.Combine(Path.GetTempPath(), $"AvsSpliceLayout-{Guid.NewGuid():N}.avs");
        try
        {
            File.WriteAllText(path, "AudioDub(BlankClip(length=80, width=96, height=64, fps=30, pixel_type=\"RGB32\"), Tone(length=4, channels=2, samplerate=48000, level=0.5))");
            var p = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 } };
            var media = new MediaItem
            {
                Id = "m1", Path = path, Kind = MediaKind.Video, FrameCount = 80, FrameCountFps = Rational.Fps30,
                Info = new() { HasVideo = true, HasAudio = true, Width = 96, Height = 64,
                    Fps = Rational.Fps30, PixelFormat = "bgra", AudioRate = 48000, AudioChannels = 2 },
            };
            p.Media.Add(media);
            Edits.AddSegment(p, media, 0, 79);
            // Three silent clips that duck the main track: 7 level pieces, so the statement wraps.
            foreach (int start in new[] { 10, 30, 50 })
                p.Timeline.Audio.Add(new AudioClip { Id = $"a{start}", MediaId = "m1", Start = start, In = 0, Out = 9, Volume = 0, MainVolume = 0.2 });
            var g = ScriptGenerator.Generate(p);
            Assert.Empty(g.Errors);
            Assert.DoesNotContain("avssplice_duck", g.Text);
            Assert.Contains("\r\nlast.Trim(0, length=10) ++ last.Trim(10, length=10).Amplify(0.2) ++ ", g.Text);
            Assert.Contains(" \\\r\n    ++ last.Trim(", g.Text);
            Assert.Contains("\r\nMixAudio(last, avssplice_aud_3, 1.0, 1.0)\r\n", g.Text);

            using var env = new ScriptEnvironment();
            using var clip = env.Eval(g.Text);
            Assert.Equal(80, clip.Info.NumFrames);
            float Peak(int frame)
            {
                int n = 48000 / 30;
                var bytes = new byte[n * clip.BytesPerAudioFrame];
                clip.GetAudio((long)frame * n, n, bytes);
                float peak = 0;
                for (int i = 0; i + 4 <= bytes.Length; i += 4) peak = Math.Max(peak, Math.Abs(BitConverter.ToSingle(bytes, i)));
                return peak;
            }
            float full = Peak(5);
            Assert.InRange(full, 0.45f, 0.55f);
            foreach (int f in new[] { 15, 35, 55 }) Assert.InRange(Peak(f), full * 0.19f, full * 0.21f);
            foreach (int f in new[] { 25, 45, 70 }) Assert.InRange(Peak(f), full * 0.99f, full * 1.01f);
        }
        finally { File.Delete(path); }
    }
}
