// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Globalization;
using AvsSplice.App;
using AvsSplice.Core.Export;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

[Collection("Source loader")]
public class ExportRangeTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(0, 0, 120, 1)]
    [InlineData(119, 119, 120, 1)]
    [InlineData(30, 59, 120, 30)]
    [InlineData(0, 119, 120, 120)]
    [InlineData(int.MaxValue - 1, int.MaxValue - 1, int.MaxValue, 1)]
    [InlineData(0, int.MaxValue - 1, int.MaxValue, int.MaxValue)]
    public void InclusiveBoundsProduceExplicitNonemptyLength(int start, int end, int total, int count)
    {
        var range = ExportRange.FromInclusive(start, end, total);
        Assert.Equal(start, range.StartFrame);
        Assert.Equal(end, range.EndFrame);
        Assert.Equal(count, range.FrameCount);
        string script = range.Script(@"C:\project folder\full.avs");
        Assert.Contains($"Trim({start}, length={count})", script);
        Assert.Contains("Import(\"C:\\project folder\\full.avs\", utf8=true)", script);
        Assert.EndsWith("\r\n", script);
        Assert.DoesNotContain("\n", script.Replace("\r\n", ""));
    }

    [Theory]
    [InlineData(-1, 1, 120)]
    [InlineData(30, 29, 120)]
    [InlineData(0, 120, 120)]
    [InlineData(int.MaxValue, int.MaxValue, 120)]
    [InlineData(0, 0, 0)]
    [InlineData(0, 0, -1)]
    [InlineData(int.MinValue, int.MaxValue, int.MaxValue)]
    public void InvalidAndEmptyRangesAreRefused(int start, int end, int total) =>
        Assert.Throws<InvalidOperationException>(() => ExportRange.FromInclusive(start, end, total));

    [Theory]
    [InlineData("", "59")]
    [InlineData("30", "")]
    [InlineData("2147483648", "59")]
    [InlineData("30", "2147483648")]
    [InlineData("30.5", "59")]
    [InlineData("30", "59.5")]
    [InlineData("1,000", "1059")]
    public void TextFieldsRequireWholeFrameNumbers(string start, string end) =>
        Assert.Throws<InvalidOperationException>(() => ExportRange.Parse(start, end, 120));

    [Fact]
    public void ParsingScriptAndDurationAreCultureSafeAndKeepFractionalFps()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var range = ExportRange.Parse(" 30 ", "+59", 120);
            Assert.Equal(30, range.FrameCount);
            var fps = new Rational(30000, 1001);
            Assert.Equal(1.001, range.DurationSeconds(120, fps.SecondsFor(120)), 12);
            string script = range.Script("C:\\project\\é \"quoted\".avs");
            Assert.Contains("Chr(34)", script);
            Assert.Contains("Trim(30, length=30)", script);
            Assert.Contains("utf8=true", script);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void DefaultRangeBadDurationAndUnsafePathsCannotGenerateAnExport()
    {
        Assert.Throws<InvalidOperationException>(() => default(ExportRange).Script("full.avs"));
        var range = ExportRange.FromInclusive(30, 59, 120);
        Assert.Throws<InvalidOperationException>(() => range.DurationSeconds(59, 4));
        Assert.Throws<InvalidOperationException>(() => range.DurationSeconds(120, double.NaN));
        Assert.Throws<InvalidOperationException>(() => range.DurationSeconds(120, double.PositiveInfinity));
        Assert.Throws<ArgumentException>(() => range.Script("file.avs\r\nreturn BlankClip()"));
    }

    [Theory]
    [InlineData(VideoEncoder.X264, AudioEncoder.FfmpegAac, false, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.X264, AudioEncoder.Qaac, false, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.FfmpegAac, false, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.FfmpegAac, true, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.Qaac, true, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.Flac, true, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.Wav, true, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.X265, AudioEncoder.FfmpegAac, false, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.SvtAv1, AudioEncoder.Opus, false, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.AomAv1, AudioEncoder.Vorbis, false, 30, 59, 30, 1)]
    [InlineData(VideoEncoder.X264, AudioEncoder.FfmpegAac, false, 0, 0, 30, 1)]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.Qaac, true, 89, 89, 30, 1)]
    [InlineData(VideoEncoder.X264, AudioEncoder.FfmpegAac, false, 30, 59, 30000, 1001)]
    public async Task RealVideoRangesAreFrameAccurateAndAllPassesUseSameTrimmedInput(VideoEncoder video, AudioEncoder audio,
        bool twoPass, int start, int end, int num, int den)
    {
        var s = new ExportSettings { Video = video, Audio = audio, Vp9TwoPass = twoPass,
            Preset = "ultrafast", X265Preset = "ultrafast", Vp9Speed = 8, SvtAv1Preset = 12, AomAv1Speed = 8 };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            var fps = new Rational(num, den);
            string source = await WriteProject(dir, fps);
            var range = ExportRange.FromInclusive(start, end, 90);
            string trimmed = await WriteRange(dir, source, range);
            s.OutputPath = Path.Combine(dir, "out" + ExportPlan.Extension(s));
            var steps = ExportPlan.Build(s, trimmed, dir, Tools.Ffmpeg!, Tools.Qaac);
            AssertInputs(steps, trimmed);
            double duration = range.DurationSeconds(90, fps.SecondsFor(90));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var runner = new ExportRunner();
            double lastProgress = 0;
            runner.Progress += (f, _) => lastProgress = f;
            await runner.RunAsync(steps, duration, cts.Token);
            Assert.Equal(1, lastProgress);
            var info = await new MediaProber(Tools.Ffprobe!).ProbeAsync(s.OutputPath);
            Assert.True(info.HasVideo);
            Assert.True(info.HasAudio);
            Assert.Equal(fps.Value, info.Fps.Value, 6);
            Assert.InRange(info.DurationSeconds, Math.Max(0, duration - 0.005), duration + 0.08);
            string probe = await RunText(Tools.Ffprobe!, ["-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames", "-of", "default=nw=1", s.OutputPath], cts.Token);
            Assert.Contains($"nb_read_frames={range.FrameCount}", probe);
            byte[] pixel = await RunBytes(Tools.Ffmpeg!, ["-v", "error", "-i", s.OutputPath, "-frames:v", "1", "-an", "-pix_fmt", "rgb24", "-f", "rawvideo", "pipe:1"], cts.Token);
            int dominant = start < 30 ? 0 : start < 60 ? 1 : 2;
            Assert.True(pixel[dominant] > pixel[(dominant + 1) % 3] + 70 && pixel[dominant] > pixel[(dominant + 2) % 3] + 70,
                $"Wrong starting frame colour: RGB {pixel[0]}/{pixel[1]}/{pixel[2]}");
            Cleanup(dir, steps, source, trimmed);
            Assert.False(File.Exists(source));
            Assert.False(File.Exists(trimmed));
            output.WriteLine($"{video}/{audio}/two-pass={twoPass}: frames {start}..{end}, {info}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(AudioEncoder.FfmpegAac, false, 30, 59)]
    [InlineData(AudioEncoder.FdkAac, false, 30, 59)]
    [InlineData(AudioEncoder.Qaac, false, 30, 59)]
    [InlineData(AudioEncoder.Qaac, true, 30, 59)]
    [InlineData(AudioEncoder.Opus, false, 30, 59)]
    [InlineData(AudioEncoder.Vorbis, false, 30, 59)]
    [InlineData(AudioEncoder.Mp3, false, 30, 59)]
    [InlineData(AudioEncoder.Flac, false, 30, 59)]
    [InlineData(AudioEncoder.Wav, false, 30, 59)]
    [InlineData(AudioEncoder.Wav, false, 0, 0)]
    public async Task RealAudioOnlyRangesIncludingDirectQaacAreAlreadyTrimmed(AudioEncoder audio, bool extra, int start, int end)
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = audio, WavBits = 24,
            ExtraArguments = extra ? "-metadata title=\"Trimmed audio\"" : "" };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            string source = await WriteProject(dir, new Rational(30, 1));
            var range = ExportRange.FromInclusive(start, end, 90);
            string trimmed = await WriteRange(dir, source, range);
            s.OutputPath = Path.Combine(dir, "audio" + ExportPlan.Extension(s));
            var steps = ExportPlan.Build(s, trimmed, dir, Tools.Ffmpeg!, Tools.Qaac);
            AssertInputs(steps, trimmed);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            double duration = range.DurationSeconds(90, 3);
            await new ExportRunner().RunAsync(steps, duration, cts.Token);
            var info = await new MediaProber(Tools.Ffprobe!).ProbeAsync(s.OutputPath);
            Assert.False(info.HasVideo);
            Assert.True(info.HasAudio);
            Assert.InRange(info.DurationSeconds, Math.Max(0, duration - 0.005), duration + 0.08);
            if (audio == AudioEncoder.Wav)
            {
                byte[] pcm = await DecodeAudio(s.OutputPath, cts.Token);
                Assert.Equal(range.FrameCount * 1600 * 4, pcm.Length); // one float channel, 48 kHz / 30 fps.
            }
            if (audio == AudioEncoder.Qaac && !extra) Assert.Equal(s.OutputPath, steps[^1].Args[^1]);
            Cleanup(dir, steps, source, trimmed);
            output.WriteLine($"Audio {audio}, frames {start}..{end}: {info}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(30, 1)]
    [InlineData(30000, 1001)]
    public async Task TrimmingFinalMixedAudioPreservesSamplesAndOriginalFadeTiming(int num, int den)
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = AudioEncoder.Wav, WavBits = 24 };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            var fps = new Rational(num, den);
            string source = await WriteProject(dir, fps, audible: true);
            var range = ExportRange.FromInclusive(20, 69, 90);
            string trimmed = await WriteRange(dir, source, range);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            s.OutputPath = Path.Combine(dir, "full.wav");
            await new ExportRunner().RunAsync(ExportPlan.Build(s, source, dir, Tools.Ffmpeg!, null), fps.SecondsFor(90), cts.Token);
            byte[] full = await DecodeAudio(s.OutputPath, cts.Token);
            s.OutputPath = Path.Combine(dir, "trimmed.wav");
            await new ExportRunner().RunAsync(ExportPlan.Build(s, trimmed, dir, Tools.Ffmpeg!, null), range.DurationSeconds(90, fps.SecondsFor(90)), cts.Token);
            byte[] part = await DecodeAudio(s.OutputPath, cts.Token);
            int startSample = (int)((long)range.StartFrame * den * 48000 / num);
            int stopSample = (int)((long)(range.EndFrame + 1) * den * 48000 / num);
            Assert.Equal((stopSample - startSample) * 4, part.Length);
            double maxError = 0, peak = 0;
            for (int i = 0; i < part.Length; i += 4)
            {
                float actual = BitConverter.ToSingle(part, i), expected = BitConverter.ToSingle(full, startSample * 4 + i);
                maxError = Math.Max(maxError, Math.Abs(actual - expected));
                peak = Math.Max(peak, Math.Abs(actual));
            }
            Assert.True(peak > 0.05, "The comparison must contain audible, faded audio, not just silence");
            Assert.InRange(maxError, 0, 0.000001);
            output.WriteLine($"{num}/{den} fps: {part.Length / 4} samples, max error {maxError}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task RuntimeRefusesRangePastActualFinalScriptLength()
    {
        var s = new ExportSettings { Type = ExportType.AudioOnly, Audio = AudioEncoder.Wav };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            string source = await WriteProject(dir, new Rational(30, 1));
            string trimmed = await WriteRange(dir, source, ExportRange.FromInclusive(0, 100, 101));
            s.OutputPath = Path.Combine(dir, "invalid.wav");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var error = await Assert.ThrowsAsync<ExportFailedException>(() => new ExportRunner().RunAsync(
                ExportPlan.Build(s, trimmed, dir, Tools.Ffmpeg!, null), 101 / 30.0, cts.Token));
            Assert.Contains("Export range exceeds", error.Log);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrimmedQaacTwoPassFailureOrCancellationCleansUpBothScriptsAndAllTemps(bool cancel)
    {
        var s = new ExportSettings { Video = VideoEncoder.Vp9, Vp9TwoPass = true, Audio = AudioEncoder.Qaac,
            ExtraArguments = cancel ? "" : "-vf ThisFilterDoesNotExist" };
        if (!HaveTools(s)) return;
        string dir = NewDirectory();
        try
        {
            string source = await WriteProject(dir, new Rational(30, 1));
            string trimmed = await WriteRange(dir, source, ExportRange.FromInclusive(30, 59, 90));
            s.OutputPath = Path.Combine(dir, "out.mkv");
            var steps = ExportPlan.Build(s, trimmed, dir, Tools.Ffmpeg!, Tools.Qaac);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var runner = new ExportRunner();
            if (cancel) runner.Progress += (_, description) => { if (description.Contains("pass 2/2")) cts.Cancel(); };
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(steps, 1, cts.Token));
            else await Assert.ThrowsAsync<ExportFailedException>(() => runner.RunAsync(steps, 1, cts.Token));
            Assert.All(ExportPlan.TempFiles(dir, steps), path => Assert.True(File.Exists(path)));
            Cleanup(dir, steps, source, trimmed);
            Assert.False(File.Exists(source));
            Assert.False(File.Exists(trimmed));
        }
        finally { Directory.Delete(dir, true); }
    }

    private bool HaveTools(ExportSettings s)
    {
        string? audio = AudioEncoding.Name(s);
        bool have = Tools.Ffmpeg != null && Tools.Ffprobe != null
            && (audio == null ? Tools.Qaac != null : FfmpegEncoders.Supports(Tools.Ffmpeg, audio))
            && (s.Type == ExportType.AudioOnly || FfmpegEncoders.Supports(Tools.Ffmpeg, VideoEncoding.Name(s.Video)));
        if (!have) output.WriteLine("SKIPPED: required tools/encoders unavailable");
        return have;
    }
    private static void AssertInputs(IReadOnlyList<ExportStep> steps, string trimmed)
    {
        foreach (var step in steps)
        {
            if (step.Args.Contains("avisynth")) Assert.Contains(trimmed, step.Args);
            Assert.DoesNotContain("-ss", step.Args);
            Assert.DoesNotContain("-t", step.Args);
            Assert.DoesNotContain("-to", step.Args);
        }
    }
    private static string NewDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avssplice-range-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
    private static async Task<string> WriteRange(string dir, string source, ExportRange range)
    {
        string path = Path.Combine(dir, "range.avs");
        await File.WriteAllTextAsync(path, range.Script(source));
        return path;
    }
    private static async Task<string> WriteProject(string dir, Rational fps, bool audible = false)
    {
        await File.WriteAllTextAsync(Path.Combine(dir, "range-helper.avsi"), "function RangeTestValue() {\r\n    return 42\r\n}\r\n");
        var p = new Project { Settings = new() { Width = 128, Height = 96, Fps = fps },
            CustomCodeStart = "Import(\"range-helper.avsi\", utf8=true)\r\nAssert(RangeTestValue() == 42, \"Relative import failed\")" };
        foreach (int colour in new[] { 0xBB2222, 0x22BB22, 0x2222BB })
            p.Timeline.Main.Add(new Segment { In = 0, Out = 29, EmptyColor = colour });
        if (audible)
        {
            string tone = Path.Combine(dir, "tone.wav");
            WriteTone(tone);
            p.Media.Add(new MediaItem { Id = "tone", Path = tone, Kind = MediaKind.Audio,
                Info = new MediaInfo { HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 3 } });
            p.Timeline.Audio.Add(new AudioClip { MediaId = "tone", In = 0, Out = 89, Start = 0, Volume = 0.5, FadeIn = 30, FadeOut = 30 });
        }
        var generated = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Tools.Ffms2 });
        Assert.Empty(generated.Errors);
        Assert.Equal(90, generated.FrameCount);
        string source = Path.Combine(dir, "timeline-é.avs");
        await File.WriteAllTextAsync(source, generated.Text);
        return source;
    }
    private static void Cleanup(string dir, IReadOnlyList<ExportStep> steps, string source, string trimmed)
    {
        foreach (string path in ExportPlan.TempFiles(dir, steps)) if (File.Exists(path)) File.Delete(path);
        File.Delete(trimmed);
        File.Delete(source);
        Assert.All(ExportPlan.TempFiles(dir, steps), path => Assert.False(File.Exists(path)));
    }
    private static Task<byte[]> DecodeAudio(string path, CancellationToken ct) => RunBytes(Tools.Ffmpeg!,
        ["-v", "error", "-i", path, "-af", "pan=mono|c0=c0", "-c:a", "pcm_f32le", "-f", "f32le", "pipe:1"], ct);
    private static async Task<string> RunText(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        Assert.Equal(0, proc.ExitCode);
        Assert.Equal("", await stderr);
        return await stdout;
    }
    private static async Task<byte[]> RunBytes(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var proc = Process.Start(psi)!;
        using var bytes = new MemoryStream();
        var stdout = proc.StandardOutput.BaseStream.CopyToAsync(bytes, ct);
        var stderr = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        await stdout;
        Assert.Equal(0, proc.ExitCode);
        Assert.Equal("", await stderr);
        return bytes.ToArray();
    }
    private static void WriteTone(string path)
    {
        const int count = 144000, rate = 48000;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8.ToArray()); writer.Write(36 + count * 4); writer.Write("WAVEfmt "u8.ToArray());
        writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(rate);
        writer.Write(rate * 4); writer.Write((short)4); writer.Write((short)16);
        writer.Write("data"u8.ToArray()); writer.Write(count * 4);
        for (int i = 0; i < count; i++)
        {
            double amplitude = i < rate ? 0.1 : i < rate * 2 ? 0.4 : 0.7;
            short sample = (short)(Math.Sin(2 * Math.PI * 440 * i / rate) * amplitude * short.MaxValue);
            writer.Write(sample); writer.Write(sample);
        }
    }
}
