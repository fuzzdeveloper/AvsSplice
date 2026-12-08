// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.FrameServer;

namespace AvsSplice.Tests;

/// <summary>End-to-end tests: app-side client talking to a real AvsSplice.Host process.</summary>
public class FrameServerTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("avssplice-fs-");

    private string WriteScript(string name, string body)
    {
        var path = Path.Combine(_dir.FullName, name);
        File.WriteAllText(path, body);
        return path;
    }

    private static string HostPath =>
        Path.Combine(AppContext.BaseDirectory, "AvsSplice.Host.exe");

    [Fact]
    public void OpensScriptAndServesFramesAndAudio()
    {
        // YV12 + 16-bit audio, exercising the preview conversions.
        var script = WriteScript("bars.avs",
            "ColorBars(width=320, height=240, pixel_type=\"YV12\").Trim(0, length=50).AssumeFPS(25)");
        using var client = FrameServerClient.Start(HostPath);
        var info = client.Open(script);

        Assert.True(info.HasVideo);
        Assert.Equal(320, info.Width);
        Assert.Equal(240, info.Height);
        Assert.Equal(50, info.FrameCount);
        Assert.Equal(25.0, info.Fps, 3);
        Assert.Contains("YUV", info.SourceFormat);

        var frame = new byte[info.FrameBytes];
        Assert.Equal(10, client.GetFrame(10, frame));
        Assert.Contains(frame, b => b != 0);

        // Clamped beyond the end.
        Assert.Equal(49, client.GetFrame(1000, frame));

        Assert.True(info.HasAudio);
        var audio = new float[4800 * info.AudioChannels];
        int got = client.GetAudio(0, 4800, audio);
        Assert.Equal(4800, got);
        Assert.Contains(audio, s => s != 0); // ColorBars has a test tone
    }

    [Fact]
    public void ScriptErrorsAreReportedAndHostSurvives()
    {
        var bad = WriteScript("bad.avs", "ThisFilterDoesNotExist()");
        var good = WriteScript("good.avs", "BlankClip(length=5, width=64, height=64)");
        using var client = FrameServerClient.Start(HostPath);

        var ex = Assert.Throws<ScriptErrorException>(() => client.Open(bad));
        Assert.Contains("ThisFilterDoesNotExist", ex.Message);

        var info = client.Open(good);
        Assert.Equal(5, info.FrameCount);
        Assert.True(client.IsAlive);
    }

    [Fact]
    public void ReopeningReplacesTheScript()
    {
        var a = WriteScript("a.avs", "BlankClip(length=5, width=64, height=64)");
        var b = WriteScript("b.avs", "BlankClip(length=9, width=128, height=32, audio_rate=0)");
        using var client = FrameServerClient.Start(HostPath);

        client.Open(a);
        var info = client.Open(b);
        Assert.Equal(9, info.FrameCount);
        Assert.Equal(128, info.Width);
        Assert.False(info.HasAudio);
        var frame = new byte[info.FrameBytes];
        client.GetFrame(3, frame);
    }

    [Fact]
    public void OpenResolvesRelativePathsFromWorkingDirectory()
    {
        // The script lives in the temp folder, but its relative Import must resolve from the
        // project folder the app passes in (opening/item code asset behaviour).
        var projectDir = Directory.CreateDirectory(Path.Combine(_dir.FullName, "project"));
        File.WriteAllText(Path.Combine(projectDir.FullName, "helper.avsi"),
            "BlankClip(length=7, width=32, height=32)");
        var script = WriteScript("main.avs", "Import(\"helper.avsi\")");
        using var client = FrameServerClient.Start(HostPath);
        var info = client.Open(script, workingDir: projectDir.FullName);
        Assert.Equal(7, info.FrameCount);
        Assert.Equal(32, info.Width);
    }

    [Fact]
    public void HostCrashIsDetected()
    {
        var script = WriteScript("x.avs", "BlankClip(length=5, width=64, height=64)");
        using var client = FrameServerClient.Start(HostPath);
        client.Open(script);
        client.Abort();
        Assert.Throws<HostCrashedException>(() => client.GetFrame(0, new byte[64 * 64 * 4]));
    }

    public void Dispose()
    {
        Directory.SetCurrentDirectory(Path.GetTempPath());
        try { _dir.Delete(true); } catch { /* host may still hold a handle briefly */ }
    }
}
