// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Text.Json;
using AvsSplice.App;
using AvsSplice.Core.Export;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

[Collection("Source loader")]
public class AudioExportTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(AudioEncoder.FfmpegAac, 16, ".m4a", "ipod", "aac")]
    [InlineData(AudioEncoder.FdkAac, 16, ".m4a", "ipod", "libfdk_aac")]
    [InlineData(AudioEncoder.Qaac, 16, ".m4a", "ipod", null)]
    [InlineData(AudioEncoder.Opus, 16, ".opus", "ogg", "libopus")]
    [InlineData(AudioEncoder.Vorbis, 16, ".ogg", "ogg", "libvorbis")]
    [InlineData(AudioEncoder.Mp3, 16, ".mp3", "mp3", "libmp3lame")]
    [InlineData(AudioEncoder.Flac, 16, ".flac", "flac", "flac")]
    [InlineData(AudioEncoder.Wav, 16, ".wav", "wav", "pcm_s16le")]
    [InlineData(AudioEncoder.Wav, 24, ".wav", "wav", "pcm_s24le")]
    public void AudioPlanHasNoVideoAndUsesMatchingStandaloneFormat(AudioEncoder audio, int bits, string extension, string muxer, string? name)
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = audio, WavBits = bits,
            Video = VideoEncoder.Vp9, Vp9TwoPass = true, Vp9Crf = 999, Vp9Speed = -1, Tune = "invalid",
            Container = VideoContainer.Mkv, OutputPath = "out" + extension };
        Assert.Equal(extension, ExportPlan.Extension(s));
        Assert.Equal(name, AudioEncoding.Name(s));
        Assert.Equal(muxer, AudioEncoding.Muxer(audio));
        var steps = ExportPlan.Build(s, "source.avs", "temp", "ffmpeg.exe", "qaac.exe");
        foreach (var step in steps)
        {
            Assert.DoesNotContain("-c:v", step.Args);
            Assert.DoesNotContain("-pass", step.Args);
            Assert.DoesNotContain("0:v:0", step.Args);
        }
        if (audio == AudioEncoder.Qaac)
        {
            Assert.Equal(2, steps.Count);
            Assert.Equal("qaac.exe", steps[^1].Exe);
            Assert.Equal(s.OutputPath, steps[^1].Args[^1]);
        }
        else
        {
            var step = Assert.Single(steps);
            Assert.Contains("-vn", step.Args);
            Assert.Equal(name, Value(step, "-c:a"));
            Assert.Equal(muxer, Value(step, "-f", last: true));
            Assert.Equal(s.OutputPath, step.Args[^1]);
            Assert.Equal(audio is AudioEncoder.FfmpegAac or AudioEncoder.FdkAac, step.Args.Contains("-movflags"));
            Assert.Equal(audio == AudioEncoder.Wav, step.Args.Contains("-rf64"));
        }
    }

    [Fact]
    public void QaacOnlyRemuxesWhenFfmpegArgumentsWereSupplied()
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = AudioEncoder.Qaac,
            ExtraArguments = "-metadata title=\"Audio title\"", OutputPath = "out.m4a" };
        var steps = ExportPlan.Build(s, "source.avs", "temp", "ffmpeg.exe", "qaac.exe");
        Assert.Equal(3, steps.Count);
        Assert.DoesNotContain("-metadata", steps[0].Args);
        Assert.DoesNotContain("-metadata", steps[1].Args);
        Assert.NotEqual(s.OutputPath, steps[1].Args[^1]);
        Assert.Equal("copy", Value(steps[^1], "-c:a"));
        Assert.Contains("title=Audio title", steps[^1].Args);
        Assert.DoesNotContain("source.avs", steps[^1].Args);
        Assert.Equal(s.OutputPath, steps[^1].Args[^1]);
    }

    [Theory]
    [InlineData(VideoEncoder.X264, AudioEncoder.Flac, VideoContainer.Mp4, ".mkv")]
    [InlineData(VideoEncoder.X264, AudioEncoder.Wav, VideoContainer.Mp4, ".mkv")]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.Wav, VideoContainer.Mp4, ".mkv")]
    [InlineData(VideoEncoder.X264, AudioEncoder.Mp3, VideoContainer.Mp4, ".mp4")]
    [InlineData(VideoEncoder.X264, AudioEncoder.Mp3, VideoContainer.Mkv, ".mkv")]
    public void NewAudioEncodersRespectVideoContainerPolicy(VideoEncoder video, AudioEncoder audio, VideoContainer container, string extension)
    {
        var s = new ExportSettings { Video = video, Audio = audio, Container = container };
        Assert.Equal(extension, ExportPlan.Extension(s));
        Assert.Equal(container, s.Container); // Policy must not replace the preferred container.
        var step = Assert.Single(ExportPlan.Build(s, "source.avs", "temp", "ffmpeg.exe", null));
        Assert.Equal(AudioEncoding.Name(s), Value(step, "-c:a"));
        Assert.Equal(extension == ".mkv" ? "matroska" : "mp4", Value(step, "-f", last: true));
        Assert.DoesNotContain("-rf64", step.Args); // WAV container option must not leak into MKV.
    }

    [Theory]
    [InlineData(AudioEncoder.Wav, 8, 192)]
    [InlineData(AudioEncoder.Wav, 32, 192)]
    [InlineData(AudioEncoder.Mp3, 16, 193)]
    public void InvalidAudioOptionsAreRejected(AudioEncoder audio, int bits, int bitrate) =>
        Assert.Throws<InvalidOperationException>(() => AudioEncoding.Arguments(new ExportSettings { Audio = audio, WavBits = bits, Mp3BitrateKbps = bitrate }));

    [Fact]
    public void OldPreferencesDefaultToVideoAndNewPreferencesCloneAndRoundTrip()
    {
        var old = JsonSerializer.Deserialize<ExportSettings>("{\"Audio\":4,\"Vp9TwoPass\":true}")!;
        Assert.Equal(AudioEncoder.Vorbis, old.Audio); // Existing numeric encoder values stay stable.
        Assert.Equal(ExportType.Video, old.Type);
        Assert.Equal(192, old.Mp3BitrateKbps);
        Assert.Equal(16, old.WavBits);
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = AudioEncoder.Wav, WavBits = 24,
            Video = VideoEncoder.Vp9, Vp9TwoPass = true, Mp3BitrateKbps = 320, Container = VideoContainer.Mp4 };
        var copy = JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(s.Clone()))!;
        Assert.Equal(s.Type, copy.Type);
        Assert.Equal(s.Audio, copy.Audio);
        Assert.Equal(s.WavBits, copy.WavBits);
        Assert.Equal(s.Mp3BitrateKbps, copy.Mp3BitrateKbps);
        Assert.Equal(s.Video, copy.Video);
        Assert.Equal(s.Vp9TwoPass, copy.Vp9TwoPass);
        Assert.Equal(s.Container, copy.Container);
    }

    [Theory]
    [InlineData(AudioEncoder.FfmpegAac, 16, false)]
    [InlineData(AudioEncoder.FdkAac, 16, false)]
    [InlineData(AudioEncoder.Qaac, 16, false)]
    [InlineData(AudioEncoder.Qaac, 16, true)]
    [InlineData(AudioEncoder.Opus, 16, false)]
    [InlineData(AudioEncoder.Vorbis, 16, false)]
    [InlineData(AudioEncoder.Mp3, 16, false)]
    [InlineData(AudioEncoder.Flac, 16, false)]
    [InlineData(AudioEncoder.Wav, 16, false)]
    [InlineData(AudioEncoder.Wav, 24, false)]
    public async Task RealAudioOnlyExportsHaveNoVideoAndCorrectCodecContainerAndMetadata(AudioEncoder audio, int bits, bool qaacExtras)
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = audio, WavBits = bits };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            string script = await WriteProject(dir);
            s.OutputPath = Path.Combine(dir, "audio" + ExportPlan.Extension(s));
            // Also verify qaac's direct M4A output replaces an existing file after confirmation.
            await File.WriteAllBytesAsync(s.OutputPath, [1, 2, 3]);
            if (audio != AudioEncoder.Qaac || qaacExtras) s.ExtraArguments = "-metadata title=\"Audio export test\"";
            var steps = ExportPlan.Build(s, script, dir, Tools.Ffmpeg!, Tools.Qaac);
            var runner = new ExportRunner();
            var progress = new List<double>();
            runner.Progress += (f, _) => { lock (progress) progress.Add(f); };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await runner.RunAsync(steps, 0.4, cts.Token);
            Assert.Equal(1, progress[^1]);
            Assert.All(progress.Zip(progress.Skip(1)), pair => Assert.True(pair.First <= pair.Second));
            var info = await new MediaProber(Tools.Ffprobe!).ProbeAsync(s.OutputPath);
            Assert.False(info.HasVideo);
            Assert.True(info.HasAudio);
            Assert.Equal(Codec(s), info.AudioCodec);
            Assert.Equal(48000, info.AudioRate);
            Assert.Equal(2, info.AudioChannels);
            Assert.InRange(info.DurationSeconds, 0.39, 0.5);
            Assert.Contains(audio is AudioEncoder.Opus or AudioEncoder.Vorbis ? "ogg" : audio == AudioEncoder.Qaac ? "m4a" : AudioEncoding.Muxer(audio) == "ipod" ? "m4a" : AudioEncoding.Muxer(audio), info.Container);
            string probe = await Probe(s.OutputPath, cts.Token);
            if (s.ExtraArguments.Length > 0) Assert.Contains("Audio export test", probe);
            if (audio == AudioEncoder.Wav) Assert.Contains($"\"bits_per_sample\": {bits}", probe);
            Cleanup(dir, steps);
            Assert.All(ExportPlan.TempFiles(dir, steps), path => Assert.False(File.Exists(path)));
            output.WriteLine($"Audio only / {audio} / {bits}-bit / extras={qaacExtras}: {info}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(AudioEncoder.Mp3, 16, VideoContainer.Mp4)]
    [InlineData(AudioEncoder.Mp3, 16, VideoContainer.Mkv)]
    [InlineData(AudioEncoder.Flac, 16, VideoContainer.Mp4)]
    [InlineData(AudioEncoder.Wav, 16, VideoContainer.Mp4)]
    [InlineData(AudioEncoder.Wav, 24, VideoContainer.Mp4)]
    public async Task RealVideoExportsSupportNewAudioEncoders(AudioEncoder audio, int bits, VideoContainer container)
    {
        var s = new ExportSettings { Audio = audio, WavBits = bits, Container = container, Preset = "ultrafast" };
        if (!HaveTools(s) || !FfmpegEncoders.Supports(Tools.Ffmpeg, "libx264")) return;
        string dir = NewDirectory();
        try
        {
            string script = await WriteProject(dir);
            s.OutputPath = Path.Combine(dir, "video" + ExportPlan.Extension(s));
            var steps = ExportPlan.Build(s, script, dir, Tools.Ffmpeg!, null);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await new ExportRunner().RunAsync(steps, 0.4, cts.Token);
            var info = await new MediaProber(Tools.Ffprobe!).ProbeAsync(s.OutputPath);
            Assert.Equal("h264", info.VideoCodec);
            Assert.Equal(Codec(s), info.AudioCodec);
            Assert.Equal((128, 96), (info.Width, info.Height));
            Assert.InRange(info.DurationSeconds, 0.39, 0.5);
            Assert.Contains(ExportPlan.Extension(s) == ".mkv" ? "matroska" : "mp4", info.Container);
            output.WriteLine($"Video / {audio} / {bits}-bit: {info}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task WavExportPreservesTimelinePlacementVolumeFadesAndSilence()
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = AudioEncoder.Wav, WavBits = 24 };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            string tone = Path.Combine(dir, "tone.wav");
            WriteTone(tone);
            var p = new Project { Settings = new() { Width = 128, Height = 96 } };
            p.Timeline.Main.Add(new Segment { In = 0, Out = 23, EmptyColor = 0x456789 });
            p.Media.Add(new MediaItem { Id = "tone", Path = tone, Kind = MediaKind.Audio,
                Info = new MediaInfo { HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 0.4 } });
            p.Timeline.Audio.Add(new AudioClip { MediaId = "tone", In = 0, Out = 11, Start = 6, Volume = 0.5, FadeIn = 3, FadeOut = 3 });
            string script = Path.Combine(dir, "mix.avs");
            var generated = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Tools.Ffms2 });
            Assert.Empty(generated.Errors);
            await File.WriteAllTextAsync(script, generated.Text);
            s.OutputPath = Path.Combine(dir, "mix.wav");
            var steps = ExportPlan.Build(s, script, dir, Tools.Ffmpeg!, null);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await new ExportRunner().RunAsync(steps, 0.8, cts.Token);
            var psi = new ProcessStartInfo(Tools.Ffmpeg!, ["-v", "error", "-i", s.OutputPath, "-af", "pan=mono|c0=c0", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"])
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var proc = Process.Start(psi)!;
            using var bytes = new MemoryStream();
            var copy = proc.StandardOutput.BaseStream.CopyToAsync(bytes, cts.Token);
            var stderr = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            await copy;
            Assert.Equal(0, proc.ExitCode);
            Assert.Equal("", await stderr);
            var samples = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes.ToArray(), 0, samples, 0, (int)bytes.Length);
            Assert.Equal(38400, samples.Length);
            double Rms(double start, double end) => Math.Sqrt(samples.Skip((int)(start * 48000)).Take((int)((end - start) * 48000)).Average(v => (double)v * v));
            Assert.InRange(Rms(0, 0.18), 0, 0.000001);
            Assert.InRange(Rms(0.65, 0.78), 0, 0.000001);
            Assert.InRange(Rms(0.35, 0.45), 0.08, 0.095); // 0.25 sine amplitude × 0.5 clip volume.
            Assert.True(Rms(0.2, 0.23) < Rms(0.35, 0.45));
            Assert.True(Rms(0.57, 0.6) < Rms(0.35, 0.45));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QaacFailureOrCancellationAfterExtractionAllowsCleanup(bool cancel)
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = AudioEncoder.Qaac };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            string script = await WriteProject(dir);
            s.OutputPath = Path.Combine(dir, "out.m4a");
            s.ExtraArguments = cancel ? "" : "-af ThisFilterDoesNotExist";
            var steps = ExportPlan.Build(s, script, dir, Tools.Ffmpeg!, Tools.Qaac);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var runner = new ExportRunner();
            if (cancel) runner.Progress += (_, description) => { if (description.StartsWith("Encoding audio")) cts.Cancel(); };
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(steps, 0.4, cts.Token));
            else await Assert.ThrowsAsync<ExportFailedException>(() => runner.RunAsync(steps, 0.4, cts.Token));
            Assert.True(File.Exists(Path.Combine(dir, "export-audio.wav")));
            Cleanup(dir, steps);
            Assert.All(ExportPlan.TempFiles(dir, steps), path => Assert.False(File.Exists(path)));
        }
        finally { Directory.Delete(dir, true); }
    }

    private bool HaveTools(ExportSettings s)
    {
        string? name = AudioEncoding.Name(s);
        bool have = Tools.Ffmpeg != null && Tools.Ffprobe != null
            && (name == null ? Tools.Qaac != null : FfmpegEncoders.Supports(Tools.Ffmpeg, name));
        if (!have) output.WriteLine("SKIPPED: required tools/encoder unavailable");
        return have;
    }
    private static string Codec(ExportSettings s) => s.Audio switch
    {
        AudioEncoder.FfmpegAac or AudioEncoder.FdkAac or AudioEncoder.Qaac => "aac",
        AudioEncoder.Mp3 => "mp3", AudioEncoder.Opus => "opus", AudioEncoder.Vorbis => "vorbis",
        _ => AudioEncoding.Name(s)!,
    };
    private static string Value(ExportStep step, string option, bool last = false)
    {
        var args = step.Args.ToList();
        return args[(last ? args.LastIndexOf(option) : args.IndexOf(option)) + 1];
    }
    private static string NewDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avssplice-audio-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
    private static async Task<string> WriteProject(string dir)
    {
        var p = new Project { Settings = new() { Width = 128, Height = 96 } };
        p.Timeline.Main.Add(new Segment { In = 0, Out = 11, EmptyColor = 0x456789 });
        string path = Path.Combine(dir, "test.avs");
        await File.WriteAllTextAsync(path, ScriptGenerator.Generate(p).Text);
        return path;
    }
    private static void Cleanup(string dir, IReadOnlyList<ExportStep> steps)
    {
        foreach (string path in ExportPlan.TempFiles(dir, steps)) if (File.Exists(path)) File.Delete(path);
    }
    private static async Task<string> Probe(string path, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(Tools.Ffprobe!, ["-v", "error", "-show_format", "-show_streams", "-of", "json", path])
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        Assert.Equal(0, proc.ExitCode);
        Assert.Equal("", await stderr);
        string json = await stdout;
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(1, doc.RootElement.GetProperty("streams").GetArrayLength());
        return json;
    }
    private static void WriteTone(string path)
    {
        const int count = 19200, rate = 48000;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8.ToArray()); writer.Write(36 + count * 4); writer.Write("WAVEfmt "u8.ToArray());
        writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(rate);
        writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8.ToArray()); writer.Write(count * 4);
        for (int i = 0; i < count; i++)
        {
            short sample = (short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 0.25 * short.MaxValue);
            writer.Write(sample); writer.Write(sample);
        }
    }
}
