using System.Diagnostics;
using AvsEditor.Core;
using AvsEditor.Core.Export;
using AvsEditor.Core.Generation;
using AvsEditor.Core.Media;
using AvsEditor.Core.Model;
using Xunit.Abstractions;

namespace AvsEditor.Tests;

public class ExportTests(ITestOutputHelper output)
{
    private const string Ffmpeg = @"C:\Users\Fuzz\bin\ffmpeg-built.exe";
    private const string Qaac = @"C:\Users\Fuzz\bin\qaac.exe";
    private const string Ffprobe = @"C:\Users\Fuzz\bin\ffprobe.exe";
    private const string Ffms2 = @"C:\Users\Fuzz\bin\ffms\x64\ffms2.dll";

    [Fact]
    public void Plan_MatchesEncode64Bat()
    {
        var s = new ExportSettings { OutputPath = @"D:\out\my video.mp4", Preset = "slower", Tune = "film" };
        var steps = ExportPlan.Build(s, @"D:\p\a.avs", @"D:\tmp", "ffmpeg.exe", "qaac.exe");
        Assert.Equal(3, steps.Count);
        Assert.Contains("-vn", steps[0].Args);
        Assert.Equal(["-q2", "-V63", @"D:\tmp\export-audio.wav", "-o", @"D:\tmp\export-audio.m4a"], steps[1].Args);
        string video = ExportPlan.ToCommandLine(steps[2]);
        Assert.Contains("-map 0:v:0 -map 1:a:0 -c:a copy -c:v libx264 -preset slower -tune film -crf 25", video);
        Assert.EndsWith("\"D:\\out\\my video.mp4\"", video);

        s.Audio = AudioEncoder.FfmpegAac;
        s.Tune = "";
        var single = ExportPlan.Build(s, @"D:\p\a.avs", @"D:\tmp", "ffmpeg.exe", null);
        Assert.Single(single);
        Assert.DoesNotContain("-tune", single[0].Args);
        Assert.Contains("aac", single[0].Args);

        s.Audio = AudioEncoder.FdkAac;
        s.FdkVbr = 5;
        var fdk = ExportPlan.Build(s, @"D:\p\a.avs", @"D:\tmp", "ffmpeg.exe", null);
        Assert.Single(fdk);
        Assert.Contains("-c:a libfdk_aac -vbr 5", ExportPlan.ToCommandLine(fdk[0]));

        Assert.Throws<InvalidOperationException>(() => ExportPlan.Build(new ExportSettings(), "a.avs", "t", "ffmpeg.exe", null));
    }

    [Fact]
    public void DetectsFdkEncoderSupport()
    {
        string? fdkFfmpeg = FindDepsFfmpeg();
        if (fdkFfmpeg == null) { output.WriteLine("SKIPPED: deps/ffmpeg missing"); return; }
        Assert.True(FfmpegEncoders.Supports(fdkFfmpeg, "libfdk_aac"));
        Assert.False(FfmpegEncoders.Supports(fdkFfmpeg, "no_such_encoder"));
        Assert.False(FfmpegEncoders.Supports(Path.Combine(Path.GetTempPath(), "no-such-ffmpeg.exe"), "aac"));
    }

    [Theory]
    [InlineData("out_time_us=1500000", 1.5)]
    [InlineData("out_time_ms=2000000", 2.0)]
    [InlineData("frame=12", null)]
    [InlineData("out_time_us=N/A", null)]
    public void ParsesProgress(string line, double? expected) => Assert.Equal(expected, ExportPlan.ParseProgressSeconds(line));

    [Theory]
    [InlineData(AudioEncoder.Qaac)]
    [InlineData(AudioEncoder.FfmpegAac)]
    [InlineData(AudioEncoder.FdkAac)]
    public async Task ExportsShortProjectToMp4(AudioEncoder audio)
    {
        string? vids = FindVids();
        string clip = vids != null ? Path.Combine(vids, "essendon-simulated-kiosk.mp4") : "";
        string small = vids != null ? Path.Combine(vids, "noaudio-low-res-clip.mp4") : "";
        // The regular test ffmpeg has no libfdk_aac, so use the deps build for that case.
        string ffmpeg = audio == AudioEncoder.FdkAac ? FindDepsFfmpeg() ?? "" : Ffmpeg;
        if (!File.Exists(clip) || !File.Exists(small) || !File.Exists(ffmpeg) || !File.Exists(Qaac) || !File.Exists(Ffprobe))
        {
            output.WriteLine("SKIPPED: media or tools missing");
            return;
        }

        string dir = Path.Combine(Path.GetTempPath(), "avsed-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var p = new Project();
            p.Settings.Width = 640;
            p.Settings.Height = 360;
            var prober = new MediaProber(Ffprobe);
            var a = new MediaItem { Id = "m1", Path = clip, Kind = MediaKind.Video, Info = await prober.ProbeAsync(clip) };
            var b = new MediaItem { Id = "m2", Path = small, Kind = MediaKind.Video, Info = await prober.ProbeAsync(small) };
            p.Media.AddRange([a, b]);
            Edits.AddSegment(p, a, 100, 129).TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 10 };
            Edits.AddSegment(p, b, 0, 29);
            var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2 });
            Assert.Equal(50, g.FrameCount);
            string avs = Path.Combine(dir, "t.avs");
            File.WriteAllText(avs, g.Text);

            var s = new ExportSettings { OutputPath = Path.Combine(dir, "out file.mp4"), Preset = "ultrafast", Audio = audio };
            var runner = new ExportRunner();
            double last = 0;
            runner.Progress += (f, _) => last = f;
            await runner.RunAsync(ExportPlan.Build(s, avs, dir, ffmpeg, Qaac), p.Settings.Fps.SecondsFor(g.FrameCount), CancellationToken.None);

            Assert.Equal(1, last);
            var info = await prober.ProbeAsync(s.OutputPath);
            output.WriteLine(info.ToString());
            Assert.Equal("h264", info.VideoCodec);
            Assert.Equal("aac", info.AudioCodec);
            Assert.Equal((640, 360), (info.Width, info.Height));
            Assert.Equal(48000, info.AudioRate);
            Assert.InRange(info.DurationSeconds, 1.6, 1.75); // 50 frames @ 30 fps
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task FailingScript_ReportsFfmpegError()
    {
        if (!File.Exists(Ffmpeg)) return;
        string dir = Path.Combine(Path.GetTempPath(), "avsed-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string avs = Path.Combine(dir, "bad.avs");
            File.WriteAllText(avs, "ThisFilterDoesNotExist()");
            var s = new ExportSettings { OutputPath = Path.Combine(dir, "o.mp4"), Audio = AudioEncoder.FfmpegAac };
            var ex = await Assert.ThrowsAsync<ExportFailedException>(() =>
                new ExportRunner().RunAsync(ExportPlan.Build(s, avs, dir, Ffmpeg, null), 1, CancellationToken.None));
            output.WriteLine(ex.Log);
            Assert.Contains("ThisFilterDoesNotExist", ex.Log);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static string? FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AvsEditor.slnx")))
                return d.FullName;
        return null;
    }

    private static string? FindVids() => FindRoot() is { } root ? Path.Combine(root, "vids") : null;

    private static string? FindDepsFfmpeg()
    {
        string? path = FindRoot() is { } root ? Path.Combine(root, "deps", "ffmpeg", "ffmpeg.exe") : null;
        return path != null && File.Exists(path) ? path : null;
    }
}
