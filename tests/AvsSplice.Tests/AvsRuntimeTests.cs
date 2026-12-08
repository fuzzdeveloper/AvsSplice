// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;

namespace AvsSplice.Tests;

/// <summary>Runtime tests against the installed AviSynth+ (requires 64-bit AviSynth.dll).</summary>
public class AvsRuntimeTests
{
    [Fact]
    public void Eval_ReturnsClipWithExpectedInfo()
    {
        using var env = new ScriptEnvironment();
        using var clip = env.Eval("BlankClip(length=25, width=64, height=48, fps=25, audio_rate=48000, channels=2, sample_type=\"float\")");
        Assert.Equal(64, clip.Info.Width);
        Assert.Equal(48, clip.Info.Height);
        Assert.Equal(25, clip.Info.NumFrames);
        Assert.Equal(25u, clip.Info.FpsNumerator / clip.Info.FpsDenominator);
        Assert.Equal(48000, clip.Info.AudioSamplesPerSecond);
        Assert.Equal(2, clip.Info.NChannels);
    }

    [Fact]
    public void CopyFrameBgra_IsTopDownAndBgrOrdered()
    {
        using var env = new ScriptEnvironment();
        // Red on top, blue at the bottom.
        using var clip = env.Eval(
            "StackVertical(BlankClip(width=8, height=4, color=$FF0000, pixel_type=\"RGB32\"), " +
            "BlankClip(width=8, height=4, color=$0000FF, pixel_type=\"RGB32\"))");
        Assert.True(clip.IsBgr32);
        int stride = clip.Info.Width * 4;
        var buf = new byte[stride * clip.Info.Height];
        clip.CopyFrameBgra(0, buf, stride);

        // Top-left pixel: red => B=0, G=0, R=255
        Assert.Equal(new byte[] { 0, 0, 255 }, buf[0..3]);
        // Bottom-left pixel: blue => B=255
        int last = (clip.Info.Height - 1) * stride;
        Assert.Equal(new byte[] { 255, 0, 0 }, buf[last..(last + 3)]);
    }

    [Fact]
    public void Invoke_ConvertToRgb32WithMatrix()
    {
        using var env = new ScriptEnvironment();
        using var yuv = env.Eval("BlankClip(width=16, height=16, pixel_type=\"YV12\", color_yuv=$EB8080)"); // white
        using var rgb = env.Invoke("ConvertToRGB32", yuv, ("matrix", "Rec709"));
        Assert.True(rgb.IsBgr32);
        var buf = new byte[16 * 4 * 16];
        rgb.CopyFrameBgra(0, buf, 16 * 4);
        Assert.InRange(buf[0], 250, 255);
    }

    [Fact]
    public void GetAudio_ReadsFloatSamples()
    {
        using var env = new ScriptEnvironment();
        using var clip = env.Eval("BlankClip(length=10, fps=10, audio_rate=1000, channels=2, sample_type=\"float\")");
        var buf = new byte[100 * clip.BytesPerAudioFrame];
        clip.GetAudio(0, 100, buf);
        Assert.All(buf, b => Assert.Equal(0, b));
    }

    [Fact]
    public void ScriptError_IsReported()
    {
        using var env = new ScriptEnvironment();
        var ex = Assert.Throws<AvisynthException>(() => env.Eval("NoSuchFunction(1)"));
        Assert.Contains("NoSuchFunction", ex.Message);
    }

    [Fact]
    public void ImportFile_ResolvesRelativePathsAndUnicodeNames()
    {
        var dir = Directory.CreateTempSubdirectory("avs ünïcode ");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "inner.avsi"), "function Make() { return BlankClip(length=7, width=32, height=32) }\n");
            var script = Path.Combine(dir.FullName, "tëst.avs");
            File.WriteAllText(script, "Import(\"inner.avsi\")\nMake()\n");
            using var env = new ScriptEnvironment();
            using var clip = env.ImportFile(script);
            Assert.Equal(7, clip.Info.NumFrames);
        }
        finally
        {
            Directory.SetCurrentDirectory(Path.GetTempPath());
            dir.Delete(true);
        }
    }
}
