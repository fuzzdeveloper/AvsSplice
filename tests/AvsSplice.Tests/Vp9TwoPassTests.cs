// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.App;
using AvsSplice.App.Dialogs;
using AvsSplice.Core.Export;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

[Collection("Source loader")]
public class Vp9TwoPassTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(AudioEncoder.FfmpegAac)]
    [InlineData(AudioEncoder.FdkAac)]
    [InlineData(AudioEncoder.Qaac)]
    [InlineData(AudioEncoder.Opus)]
    [InlineData(AudioEncoder.Vorbis)]
    [InlineData(AudioEncoder.Mp3)]
    [InlineData(AudioEncoder.Flac)]
    [InlineData(AudioEncoder.Wav)]
    public void PlanUsesAudioFreeAnalysisAndCustomArgumentsOnlyOnFinalPass(AudioEncoder audio)
    {
        var s = new ExportSettings { Video = VideoEncoder.Vp9, Vp9TwoPass = true, Vp9Speed = 8, Audio = audio,
            OutputPath = @"D:\out file.mkv", ExtraArguments = "-crf 29 -cpu-used 7 -metadata title=\"Custom title\"" };
        var steps = ExportPlan.Build(s, @"D:\source.avs", @"D:\temp dir", "ffmpeg.exe", "qaac.exe");
        Assert.Equal(audio == AudioEncoder.Qaac ? 4 : 2, steps.Count);
        var first = steps[^2];
        var final = steps[^1];
        Assert.Contains("pass 1/2", first.Description);
        Assert.Contains("pass 2/2", final.Description);
        Assert.True(first.ReportsProgress);
        Assert.True(final.ReportsProgress);
        Assert.Equal("NUL", first.Args[^1]);
        Assert.Contains("-an", first.Args);
        Assert.DoesNotContain("-c:a", first.Args);
        Assert.DoesNotContain("-cpu-used", first.Args);
        Assert.DoesNotContain("-speed", first.Args);
        Assert.DoesNotContain("-metadata", first.Args);
        Assert.Contains("-crf 32", ExportPlan.ToCommandLine(first));
        Assert.Contains("-b:v 0", ExportPlan.ToCommandLine(first));
        Assert.Contains("-f null", ExportPlan.ToCommandLine(first));
        Assert.Contains("-crf 29 -cpu-used 7", ExportPlan.ToCommandLine(final));
        Assert.Contains("Custom title", final.Args.Single(a => a.StartsWith("title=")));
        Assert.Contains("-b:v 0", ExportPlan.ToCommandLine(final));
        Assert.Equal("1", Value(first, "-pass"));
        Assert.Equal("2", Value(final, "-pass"));
        Assert.Equal(Value(first, "-passlogfile"), Value(final, "-passlogfile"));
        Assert.Equal(@"D:\out file.mkv", final.Args[^1]);
        Assert.DoesNotContain("-an", final.Args);
        Assert.Contains("-c:a", final.Args);
        if (audio == AudioEncoder.Qaac)
        {
            Assert.Equal("Extracting audio", steps[0].Description);
            Assert.Equal("qaac.exe", steps[1].Exe);
            Assert.DoesNotContain(@"D:\temp dir\export-audio.m4a", first.Args);
            Assert.Contains("-c:a copy", ExportPlan.ToCommandLine(final));
        }
    }

    [Theory]
    [InlineData(VideoEncoder.X264, true)]
    [InlineData(VideoEncoder.X265, true)]
    [InlineData(VideoEncoder.SvtAv1, true)]
    [InlineData(VideoEncoder.AomAv1, true)]
    [InlineData(VideoEncoder.Vp9, false)]
    public void TwoPassIsOnlyUsedForVp9WhenChecked(VideoEncoder video, bool enabled)
    {
        var s = new ExportSettings { Video = video, Vp9TwoPass = enabled, Audio = AudioEncoder.FfmpegAac };
        var step = Assert.Single(ExportPlan.Build(s, "source.avs", "temp", "ffmpeg.exe", null));
        Assert.DoesNotContain("-pass", step.Args);
        Assert.DoesNotContain("-passlogfile", step.Args);
    }

    [Fact]
    public void LogsAreUniqueAndCleanupOnlyIncludesThisRunsExactFiles()
    {
        var s = new ExportSettings { Video = VideoEncoder.Vp9, Vp9TwoPass = true, Audio = AudioEncoder.FfmpegAac };
        var a = ExportPlan.Build(s, "source.avs", @"D:\temp", "ffmpeg.exe", null);
        var b = ExportPlan.Build(s, "source.avs", @"D:\temp", "ffmpeg.exe", null);
        string aLog = Value(a[0], "-passlogfile") + "-0.log";
        string bLog = Value(b[0], "-passlogfile") + "-0.log";
        Assert.NotEqual(aLog, bLog);
        Assert.Equal([@"D:\temp\export-audio.wav", @"D:\temp\export-audio.m4a", aLog], ExportPlan.TempFiles(@"D:\temp", a));
        Assert.DoesNotContain(bLog, ExportPlan.TempFiles(@"D:\temp", a));
    }

    [Fact]
    public void CheckboxOnlyOccupiesSpaceForVp9AndPreservesChoiceThroughSwitchesAndSimpleMode() => OnSta(() =>
    {
        var settings = new AppSettings { SimpleMode = false };
        settings.Export.Audio = AudioEncoder.FfmpegAac;
        settings.Export.Vp9TwoPass = true;
        var source = new ExportSource(() => (null, "not exporting"), 1, @"C:\video.mp4", 30);
        var dialog = new ExportDialog(settings, source, @"C:\unused");
        var video = (ComboBox)dialog.FindName("VideoBox");
        var panel = (DockPanel)dialog.FindName("VideoPanel");
        var check = (CheckBox)dialog.FindName("Vp9TwoPassBox");
        if (!video.Items.Cast<ComboBoxItem>().Any(i => (VideoEncoder)i.Tag == VideoEncoder.Vp9 && i.IsEnabled))
        { dialog.Close(); return; }
        void Choose(VideoEncoder encoder) => video.SelectedItem = video.Items.Cast<ComboBoxItem>().Single(i => (VideoEncoder)i.Tag == encoder);
        void Layout() { panel.Measure(new Size(500, double.PositiveInfinity)); panel.Arrange(new Rect(0, 0, 500, panel.DesiredSize.Height)); }
        Choose(VideoEncoder.X264);
        Layout();
        Assert.Equal(Visibility.Collapsed, check.Visibility);
        Assert.Equal(500, video.ActualWidth);
        Choose(VideoEncoder.Vp9);
        Layout();
        Assert.Equal(Visibility.Visible, check.Visibility);
        Assert.True(video.ActualWidth < 500);
        Assert.True(check.IsChecked);
        Assert.True(dialog.ReadSettings().Vp9TwoPass);
        check.IsChecked = false;
        Choose(VideoEncoder.X264);
        Layout();
        Assert.Equal(Visibility.Collapsed, check.Visibility);
        Assert.Equal(500, video.ActualWidth);
        Choose(VideoEncoder.Vp9);
        Assert.False(check.IsChecked);
        Assert.False(dialog.ReadSettings().Vp9TwoPass);
        dialog.Close();
        settings.SimpleMode = true;
        var simple = new ExportDialog(settings, source, @"C:\unused");
        Assert.Equal(Visibility.Collapsed, ((CheckBox)simple.FindName("Vp9TwoPassBox")).Visibility);
        Assert.False(simple.ReadSettings().Vp9TwoPass);
        Assert.True(simple.RememberSettings(simple.ReadSettings()).Vp9TwoPass);
        simple.Close();
    });

    [Theory]
    [InlineData(AudioEncoder.FfmpegAac)]
    [InlineData(AudioEncoder.FdkAac)]
    [InlineData(AudioEncoder.Qaac)]
    [InlineData(AudioEncoder.Opus)]
    [InlineData(AudioEncoder.Vorbis)]
    [InlineData(AudioEncoder.Mp3)]
    [InlineData(AudioEncoder.Flac)]
    [InlineData(AudioEncoder.Wav)]
    public async Task RealTwoPassExportsRetainAudioAndCleanupLogs(AudioEncoder audio)
    {
        if (!HaveTools(audio)) return;
        string dir = NewDirectory();
        try
        {
            string script = await WriteProject(dir);
            var s = new ExportSettings { Video = VideoEncoder.Vp9, Vp9TwoPass = true, Vp9Speed = 8, Audio = audio,
                OutputPath = Path.Combine(dir, "out.mkv"), ExtraArguments = "-crf 29 -metadata title=\"Two-pass test\"" };
            var steps = ExportPlan.Build(s, script, dir, Tools.Ffmpeg!, Tools.Qaac);
            var runner = new ExportRunner();
            var progress = new List<double>();
            runner.Progress += (f, _) => { lock (progress) progress.Add(f); };
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await runner.RunAsync(steps, 0.4, cts.Token);
            Assert.Equal(1, progress[^1]);
            Assert.All(progress.Zip(progress.Skip(1)), pair => Assert.True(pair.First <= pair.Second));
            string log = Value(steps[^2], "-passlogfile") + "-0.log";
            Assert.True(File.Exists(log), "VP9 first-pass statistics were not written at the explicit prefix");
            var info = await new MediaProber(Tools.Ffprobe!).ProbeAsync(s.OutputPath);
            Assert.Equal("vp9", info.VideoCodec);
            Assert.Equal(audio switch { AudioEncoder.Opus => "opus", AudioEncoder.Vorbis => "vorbis", AudioEncoder.Mp3 => "mp3",
                AudioEncoder.Flac => "flac", AudioEncoder.Wav => "pcm_s16le", _ => "aac" }, info.AudioCodec);
            Assert.Equal((128, 96), (info.Width, info.Height));
            Assert.InRange(info.DurationSeconds, 0.39, 0.5);
            string probe = await Probe(s.OutputPath, cts.Token);
            Assert.Contains("nb_read_frames=12", probe);
            Assert.Contains("TAG:title=Two-pass test", probe);
            Cleanup(dir, steps);
            Assert.False(File.Exists(log));
            Assert.Empty(Directory.GetFiles(dir, "*pass*.log"));
            output.WriteLine($"Two-pass VP9 / {audio}: {info}");
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailureOrCancellationAfterAnalysisAllowsExactLogCleanup(bool cancel)
    {
        if (!HaveTools(AudioEncoder.FfmpegAac)) return;
        string dir = NewDirectory();
        try
        {
            string script = await WriteProject(dir);
            var s = new ExportSettings { Video = VideoEncoder.Vp9, Vp9TwoPass = true, Audio = AudioEncoder.FfmpegAac,
                OutputPath = Path.Combine(dir, "out.mkv"), ExtraArguments = cancel ? "" : "-vf ThisFilterDoesNotExist" };
            var steps = ExportPlan.Build(s, script, dir, Tools.Ffmpeg!, null);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var runner = new ExportRunner();
            if (cancel) runner.Progress += (_, description) => { if (description.Contains("pass 2/2")) cts.Cancel(); };
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(steps, 0.4, cts.Token));
            else
            {
                var error = await Assert.ThrowsAsync<ExportFailedException>(() => runner.RunAsync(steps, 0.4, cts.Token));
                Assert.Contains("pass 2/2", error.Message);
            }
            string log = Value(steps[0], "-passlogfile") + "-0.log";
            Assert.True(File.Exists(log));
            Cleanup(dir, steps);
            Assert.False(File.Exists(log));
        }
        finally { Directory.Delete(dir, true); }
    }

    private bool HaveTools(AudioEncoder audio)
    {
        string name = AudioEncoding.Name(new ExportSettings { Audio = audio }) ?? "aac";
        bool found = Tools.Ffprobe != null && FfmpegEncoders.Supports(Tools.Ffmpeg, "libvpx-vp9")
            && (audio == AudioEncoder.Qaac ? Tools.Qaac != null : FfmpegEncoders.Supports(Tools.Ffmpeg, name));
        if (!found) output.WriteLine("SKIPPED: required tools/encoders unavailable");
        return found;
    }
    private static string Value(ExportStep step, string option) => step.Args[step.Args.ToList().IndexOf(option) + 1];
    private static string NewDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avssplice-vp9-two-pass-" + Guid.NewGuid().ToString("N"));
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
        var psi = new ProcessStartInfo(Tools.Ffprobe!, ["-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames:format_tags=title", "-of", "default=nw=1", path])
            { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEndAsync(ct);
        var stderr = proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        Assert.Equal(0, proc.ExitCode);
        Assert.Equal("", await stderr);
        return await stdout;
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
