// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using AvsSplice.App;
using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

public class ProjectSourceTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("AvsSpliceProjectSources").FullName;

    [Theory]
    [InlineData(SourceLoader.FFMS2)]
    [InlineData(SourceLoader.LSMASHWorks)]
    public void Preamble_AlwaysLoadsOnlySelectedPluginBeforeWrappersAndProjectStartCode(SourceLoader loader)
    {
        var p = new Project { Settings = new() { SourceLoader = loader } };
        p.CustomCodeStart = "Assert(FunctionExists(\"ProjectVideoSource\"))\nAssert(FunctionExists(\"ProjectAudioSource\"))";
        var group = new Group { Id = "g1" };
        var image = new MediaItem { Id = "m1", Path = "image.bmp", Kind = MediaKind.Image };
        p.Media.Add(image);
        group.Content.Main.Add(new Segment { Id = "s1", MediaId = image.Id, Out = 4 });
        p.Groups.Add(group);
        p.Timeline.Main.Add(new Segment { Id = "s2", GroupId = group.Id, Out = 4 });
        var opts = new GeneratorOptions { Ffms2Path = "ffms2.dll", LsmashPath = "LSMASHSource.dll" };
        string selected = loader == SourceLoader.FFMS2 ? "ffms2.dll" : "LSMASHSource.dll";
        string other = loader == SourceLoader.FFMS2 ? "LSMASHSource.dll" : "ffms2.dll";
        foreach (var script in new[] { ScriptGenerator.Generate(p, opts), ScriptGenerator.GenerateGroup(p, group, opts) })
        {
            Assert.Empty(script.Errors);
            string text = script.Text;
            int load = text.IndexOf($"LoadPlugin(\"{selected}\")", StringComparison.Ordinal);
            int video = text.IndexOf("function ProjectVideoSource", StringComparison.Ordinal);
            int audio = text.IndexOf("function ProjectAudioSource", StringComparison.Ordinal);
            int opening = text.IndexOf("# ---- project start custom code", StringComparison.Ordinal);
            Assert.True(load >= 0 && load < video && video < audio && audio < opening, text);
            Assert.DoesNotContain($"LoadPlugin(\"{other}\")", text);
        }
        // Source previews omit project code, but still provide both loader wrappers.
        string preview = ScriptGenerator.GenerateMediaPreview(p, image, options: opts).Text;
        Assert.Contains($"LoadPlugin(\"{selected}\")", preview);
        Assert.Contains("function ProjectVideoSource", preview);
        Assert.Contains("function ProjectAudioSource", preview);
        Assert.DoesNotContain("# ---- project start custom code", preview);
    }

    [Theory]
    [InlineData(SourceLoader.FFMS2)]
    [InlineData(SourceLoader.LSMASHWorks)]
    public async Task Wrappers_RuntimeSupportDefaultsSharedOptionsAndImageOnlyGroupCustomCode(SourceLoader loader)
    {
        var opts = TestSourceTools.Discover();
        string? plugin = loader == SourceLoader.FFMS2 ? opts.Ffms2Path : opts.LsmashPath;
        string? ffmpeg = TestSourceTools.Ffmpeg();
        if (plugin == null || ffmpeg == null)
        {
            output.WriteLine($"SKIPPED: {loader} or ffmpeg unavailable");
            return;
        }
        string media = Path.Combine(_dir, "sources.mkv");
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (string arg in new[] {
            "-hide_banner", "-nostdin", "-v", "error",
            "-f", "lavfi", "-i", "color=c=red:s=32x32:r=10:d=0.4",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=8000:duration=0.4",
            "-f", "lavfi", "-i", "color=c=blue:s=32x32:r=10:d=0.4",
            "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=16000:duration=0.4",
            "-map", "0:v", "-map", "1:a", "-map", "2:v", "-map", "3:a",
            "-c:v", "ffv1", "-threads", "1", "-c:a", "pcm_s16le", media })
            psi.ArgumentList.Add(arg);
        using (var process = Process.Start(psi)!)
        {
            string error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, error);
        }

        string path = AvsSyntax.Quote(media);
        string cache = AvsSyntax.Quote(Path.Combine(_dir, "custom-index"));
        var p = new Project { Settings = new() { SourceLoader = loader, Width = 32, Height = 32, Fps = new(10, 1), PixelType = PixelType.RGB32 } };
        p.CustomCodeStart = $"""
            avssplice_default_video = ProjectVideoSource({path})
            avssplice_default_audio = ProjectAudioSource({path})
            Assert(avssplice_default_video.FrameCount == 4)
            Assert(HasAudio(avssplice_default_audio))
            avssplice_chosen_video = ProjectVideoSource({path}, track=2, cache=true, cachefile={cache}, fpsnum=20, fpsden=1, threads=1, colorspace="RGB32")
            avssplice_chosen_audio = ProjectAudioSource({path}, track=3, cache=true, cachefile={cache}, drc_scale=0.0, av_sync=true, fill_gaps=1)
            Assert(IsRGB32(avssplice_chosen_video))
            Assert(FrameRate(avssplice_chosen_video) == 20)
            Assert(AudioRate(avssplice_chosen_audio) == 16000)
            avssplice_unsynced_audio = ProjectAudioSource({path}, cache=false, av_sync=false, fill_gaps=0)
            Assert(HasAudio(avssplice_unsynced_audio))
            """;
        string imagePath = Path.Combine(_dir, "image.bmp");
        WriteBmp(imagePath);
        var image = new MediaItem { Id = "m1", Path = imagePath, Kind = MediaKind.Image,
            Info = new() { HasVideo = true, Width = 32, Height = 32, PixelFormat = "rgb24" } };
        p.Media.Add(image);
        var group = new Group { Id = "g1" };
        group.Content.Main.Add(new Segment { Id = "s1", MediaId = image.Id, Out = 3,
            CustomCode = $"""
                avssplice_picture = ProjectVideoSource({path}, track=2, cache=false).ConvertToRGB32().AssumeFPS(10)
                avssplice_sound = ProjectAudioSource({path}, track=3, cache=false, av_sync=true).ConvertAudioToFloat().ResampleAudio(48000)
                avssplice_sound = MergeChannels(avssplice_sound, avssplice_sound)
                return AudioDub(avssplice_picture, avssplice_sound)
                """ });
        p.Groups.Add(group);
        p.Timeline.Main.Add(new Segment { Id = "s2", GroupId = group.Id, Out = 3 });

        foreach (var script in new[] { ScriptGenerator.Generate(p, opts), ScriptGenerator.GenerateGroup(p, group, opts) })
        {
            Assert.Empty(script.Errors);
            using var env = new ScriptEnvironment();
            using var clip = env.Eval(script.Text);
            Assert.Equal(4, clip.Info.NumFrames);
            var pixels = new byte[32 * 32 * 4];
            clip.CopyFrameBgra(0, pixels, 32 * 4);
            Assert.True(pixels[0] > 240 && pixels[2] < 10, "Custom code must select the blue video stream.");
            var samples = new byte[512 * 2 * sizeof(float)];
            clip.GetAudio(0, 512, samples);
            Assert.Contains(samples, b => b != 0);
        }
        Assert.True(File.Exists(Path.Combine(_dir, "custom-index")));
    }

    private static void WriteBmp(string path)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write((ushort)0x4D42); writer.Write(54 + 32 * 32 * 3); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(32); writer.Write(32); writer.Write((ushort)1); writer.Write((ushort)24);
        writer.Write(0); writer.Write(32 * 32 * 3); writer.Write(new byte[16]); writer.Write(new byte[32 * 32 * 3]);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}

/// <summary>
/// Resolve the app's external tools through its own settings and discovery (saved settings, then
/// the app folder, PATH and a bundled tools folder) rather than hard-coding one machine's paths.
/// Global test state is restored after each lookup.
/// </summary>
internal static class TestSourceTools
{
    public static GeneratorOptions Discover() => new() { Ffms2Path = Ffms2(), LsmashPath = Lsmash() };

    public static string? Ffmpeg() => WithSettings(() => Tools.Ffmpeg) ?? RepoBundled("ffmpeg.exe");
    public static string? Ffprobe() => WithSettings(() => Tools.Ffprobe) ?? RepoBundled("ffprobe.exe");
    public static string? Qaac() => WithSettings(() => Tools.Qaac);
    public static string? Ffms2() => WithSettings(() => Tools.Ffms2);
    public static string? Lsmash() => WithSettings(() => Tools.Lsmash);

    private static T WithSettings<T>(Func<T> resolve)
    {
        var saved = Tools.Settings;
        try { Tools.Settings = AppSettings.Load(); return resolve(); }
        finally { Tools.Settings = saved; }
    }

    /// <summary>Tools shipped in the repo (installer-extras\tools) for tests and the installer.</summary>
    private static string? RepoBundled(string fileName)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            string bundled = Path.Combine(d.FullName, "installer-extras", "tools", fileName);
            if (File.Exists(bundled)) return bundled;
        }
        return null;
    }
}
