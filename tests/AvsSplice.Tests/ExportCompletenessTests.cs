// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.Json;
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
public class ExportCompletenessTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(VideoEncoder.X264, "libx264", "-preset medium", 25)]
    [InlineData(VideoEncoder.X265, "libx265", "-preset medium", 30)]
    [InlineData(VideoEncoder.Vp9, "libvpx-vp9", "-cpu-used 4 -b:v 0", 32)]
    [InlineData(VideoEncoder.SvtAv1, "libsvtav1", "-preset 8 -pix_fmt yuv420p", 32)]
    [InlineData(VideoEncoder.AomAv1, "libaom-av1", "-cpu-used 6 -b:v 0", 32)]
    public void EncoderSpecificArguments(VideoEncoder encoder, string name, string speed, int quality)
    {
        var s = new ExportSettings { Video = encoder, Audio = AudioEncoder.FfmpegAac, Tune = "film", OutputPath = "out.mp4" };
        var step = Assert.Single(ExportPlan.Build(s, "a.avs", "temp", "ffmpeg.exe", null));
        string command = ExportPlan.ToCommandLine(step);
        Assert.Contains("-c:v " + name, command);
        Assert.Contains(speed, command);
        Assert.Contains("-crf " + quality, command);
        if (encoder != VideoEncoder.X264) Assert.DoesNotContain("-tune", step.Args);
        Assert.Contains(name, step.Description);
        Assert.Equal(encoder == VideoEncoder.Vp9 ? VideoContainer.Mkv : VideoContainer.Mp4, VideoEncoding.EffectiveContainer(s));
    }

    [Theory]
    [InlineData(AudioEncoder.Opus, "-c:a libopus -b:a 128k -ar 48000")]
    [InlineData(AudioEncoder.Vorbis, "-c:a libvorbis -q:a 5")]
    public void AdditionalAudioEncoders(AudioEncoder audio, string expected)
    {
        var s = new ExportSettings { Audio = audio, OutputPath = "out.mkv" };
        Assert.Contains(expected, ExportPlan.ToCommandLine(Assert.Single(ExportPlan.Build(s, "a.avs", "temp", "ffmpeg.exe", null))));
    }

    [Theory]
    [InlineData(VideoEncoder.X264, AudioEncoder.FfmpegAac, VideoContainer.Mp4, ".mp4")]
    [InlineData(VideoEncoder.X265, AudioEncoder.Opus, VideoContainer.Mp4, ".mp4")]
    [InlineData(VideoEncoder.AomAv1, AudioEncoder.FfmpegAac, VideoContainer.Mkv, ".mkv")]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.FfmpegAac, VideoContainer.Mp4, ".mkv")]
    [InlineData(VideoEncoder.X264, AudioEncoder.Vorbis, VideoContainer.Mp4, ".mkv")]
    public void ContainerPolicyIsEnforcedInPlan(VideoEncoder video, AudioEncoder audio, VideoContainer container, string extension)
    {
        var s = new ExportSettings { Video = video, Audio = audio, Container = container, OutputPath = "out" + extension };
        var args = Assert.Single(ExportPlan.Build(s, "a.avs", "temp", "ffmpeg.exe", null)).Args;
        Assert.Equal(extension, VideoEncoding.Extension(s));
        Assert.Equal(extension == ".mp4", args.Contains("-movflags"));
        Assert.Equal(extension == ".mp4" ? "mp4" : "matroska", args[args.Count - 4]);
    }

    [Fact]
    public void ExtraArgumentsSupportQuotesBackslashesAndOverrideDefaults()
    {
        var s = new ExportSettings { Audio = AudioEncoder.FfmpegAac, OutputPath = "out.mp4",
            ExtraArguments = "-crf 20 -metadata title=\"My video\" -metadata comment=\"C:\\media\\foo\" -shortest" };
        var extra = FfmpegArguments.Parse(s.ExtraArguments);
        Assert.Equal(["-crf", "20", "-metadata", "title=My video", "-metadata", @"comment=C:\media\foo", "-shortest"], extra);
        var args = Assert.Single(ExportPlan.Build(s, "a.avs", "temp", "ffmpeg.exe", null)).Args.ToList();
        Assert.True(args.LastIndexOf("-crf") > args.IndexOf("-crf"));
        Assert.True(args.LastIndexOf("-crf") < args.IndexOf("-progress"));
        Assert.Equal(["-metadata", "title="], FfmpegArguments.Parse("-metadata title=\"\""));
        Assert.Equal(["-q:a", "-1"], FfmpegArguments.Parse("-q:a -1"));
        Assert.Equal(["-metadata", "title=A\"B"], FfmpegArguments.Parse("-metadata \"title=A\\\"B\""));
    }

    [Fact]
    public void DisplayedArgumentsRoundTripWithEmbeddedQuotesAndTrailingBackslashes()
    {
        string value = "title=My \"quoted\" video C:\\media folder\\";
        var step = new ExportStep("test", "ffmpeg.exe", ["-metadata", value], false);
        string command = ExportPlan.ToCommandLine(step);
        Assert.Equal(["-metadata", value], FfmpegArguments.Parse(command[("ffmpeg.exe ".Length)..]));
    }

    [Fact]
    public void EncoderCacheStoresWholeListAndInvalidatesSameSizeReplacements()
    {
        string? ffmpeg = Tools.Ffmpeg;
        if (!FfmpegEncoders.Supports(ffmpeg, "libx264") || !FfmpegEncoders.Supports(ffmpeg, "libopus"))
        { output.WriteLine("SKIPPED: ffmpeg encoders unavailable"); return; }
        string dir = Path.Combine(Path.GetTempPath(), "avssplice-encoder-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string copy = Path.Combine(dir, "ffmpeg.exe");
        try
        {
            File.Copy(ffmpeg!, copy);
            Assert.True(FfmpegEncoders.Supports(copy, "libx264"));
            DateTime stamp = File.GetLastWriteTimeUtc(copy);
            // Break the executable without changing its length. Unchanged stamp uses the whole cached list.
            using (var stream = new FileStream(copy, FileMode.Open, FileAccess.Write)) stream.Write(new byte[128]);
            File.SetLastWriteTimeUtc(copy, stamp);
            Assert.True(FfmpegEncoders.Supports(copy, "libopus"));
            File.SetLastWriteTimeUtc(copy, stamp.AddSeconds(2));
            Assert.False(FfmpegEncoders.Supports(copy, "libopus"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("-i other.avs")]
    [InlineData("-progress pipe:2")]
    [InlineData("-f matroska")]
    [InlineData("-c:v libx265")]
    [InlineData("-codec:a libopus")]
    [InlineData("-vn")]
    [InlineData("-t 3")]
    [InlineData("-frames:v 3")]
    [InlineData("-map 1:a")]
    [InlineData("other.mp4")]
    [InlineData("-crf 20 other.mp4")]
    [InlineData("-crf")]
    [InlineData("-metadata \"broken")]
    public void ExtraArgumentsCannotHijackPipeline(string text) => Assert.Throws<InvalidOperationException>(() => FfmpegArguments.Parse(text));

    [Fact]
    public void ParsesExactEncoderNamesNotDescriptionsOrLegend()
    {
        var names = FfmpegEncoders.Parse(" V..... = Video\n V....D libx264 description mentioning libx265\n A....D libopus Opus\n");
        Assert.Equal(2, names.Count);
        Assert.Contains("libx264", names);
        Assert.Contains("libopus", names);
        Assert.DoesNotContain("libx265", names);
        Assert.False(FfmpegEncoders.Supports("does-not-exist.exe", "libx264"));
    }

    [Fact]
    public void SimpleExportForcesOriginalPipelineAndPreservesAdvancedChoices() => OnSta(() =>
    {
        var settings = new AppSettings { SimpleMode = true };
        settings.Export.Video = VideoEncoder.SvtAv1;
        settings.Export.Audio = AudioEncoder.Vorbis;
        settings.Export.Container = VideoContainer.Mkv;
        settings.Export.ExtraArguments = "-crf 17";
        settings.Export.Tune = "grain";
        string before = JsonSerializer.Serialize(settings.Export);
        var dialog = Dialog(settings);
        foreach (string name in new[] { "VideoLabel", "VideoBox", "ContainerLabel", "ContainerPanel", "ExtraPanel", "AudioPanel", "TunePanel" })
            Assert.Equal(Visibility.Collapsed, ((UIElement)dialog.FindName(name)).Visibility);
        var s = dialog.ReadSettings();
        Assert.Equal(VideoEncoder.X264, s.Video);
        Assert.Equal(AudioEncoder.FfmpegAac, s.Audio);
        Assert.Equal(VideoContainer.Mp4, s.Container);
        Assert.Equal("", s.ExtraArguments);
        Assert.Equal("", s.Tune);
        Assert.EndsWith(".mp4", ((TextBox)dialog.FindName("OutputBox")).Text);
        Assert.Equal(before, JsonSerializer.Serialize(dialog.RememberSettings(s)));
        Assert.Equal(before, JsonSerializer.Serialize(settings.Export));
        dialog.Close();
    });

    [Fact]
    public void AdvancedDialogSwitchesControlsAndForcesAndRestoresContainer() => OnSta(() =>
    {
        var previous = Tools.Settings;
        try
        {
            Tools.Settings = new AppSettings();
            if (!FfmpegEncoders.Supports(Tools.Ffmpeg, "libx265") || !FfmpegEncoders.Supports(Tools.Ffmpeg, "libvpx-vp9")) return;
            var settings = new AppSettings { SimpleMode = false };
            settings.Export.Audio = AudioEncoder.FfmpegAac;
            var dialog = Dialog(settings);
            var video = (ComboBox)dialog.FindName("VideoBox");
            var preset = (ComboBox)dialog.FindName("PresetBox");
            var quality = (Slider)dialog.FindName("CrfSlider");
            void Choose(VideoEncoder encoder) => video.SelectedItem = video.Items.Cast<ComboBoxItem>().Single(i => (VideoEncoder)i.Tag == encoder);
            Choose(VideoEncoder.X265);
            quality.Value = 21;
            preset.SelectedItem = "slow";
            Assert.Equal(Visibility.Collapsed, ((UIElement)dialog.FindName("TunePanel")).Visibility);
            Choose(VideoEncoder.Vp9);
            Assert.Equal("4", preset.SelectedItem);
            Assert.Equal("Speed", ((TextBlock)dialog.FindName("PresetLabel")).Text);
            Assert.Equal(63, quality.Maximum);
            quality.Value = 25;
            Assert.Equal("high quality", ((TextBlock)dialog.FindName("CrfHint")).Text);
            quality.Value = 32;
            Assert.Equal("good quality", ((TextBlock)dialog.FindName("CrfHint")).Text);
            quality.Value = 38;
            Assert.Equal("smaller file, visible loss", ((TextBlock)dialog.FindName("CrfHint")).Text);
            Assert.NotNull(((TextBlock)dialog.FindName("CrfHint")).ToolTip);
            Assert.False(((ComboBox)dialog.FindName("ContainerBox")).IsEnabled);
            Assert.EndsWith(".mkv", ((TextBox)dialog.FindName("OutputBox")).Text);
            Choose(VideoEncoder.X265);
            Assert.Equal(21, quality.Value);
            Assert.Equal("slow", preset.SelectedItem);
            Assert.True(((ComboBox)dialog.FindName("ContainerBox")).IsEnabled);
            Assert.EndsWith(".mp4", ((TextBox)dialog.FindName("OutputBox")).Text);
            ((TextBox)dialog.FindName("FdkBox")).Text = "invalid but not selected";
            Assert.Equal(21, dialog.ReadSettings().X265Crf);
            if (FfmpegEncoders.Supports(Tools.Ffmpeg, "libvorbis"))
            {
                var audio = (ComboBox)dialog.FindName("AudioBox");
                audio.SelectedItem = audio.Items.Cast<ComboBoxItem>().Single(i => (AudioEncoder)i.Tag == AudioEncoder.Vorbis);
                Assert.False(((ComboBox)dialog.FindName("ContainerBox")).IsEnabled);
                Assert.EndsWith(".mkv", ((TextBox)dialog.FindName("OutputBox")).Text);
            }
            dialog.Close();
        }
        finally { Tools.Settings = previous; }
    });

    [Theory]
    [InlineData(VideoEncoder.X264, 19, 23, 27, 18, 22, 26, 30)]
    [InlineData(VideoEncoder.X265, 24, 28, 32, 23, 27, 31, 35)]
    [InlineData(VideoEncoder.AomAv1, 23, 30, 40, 21, 28, 37, 47)]
    [InlineData(VideoEncoder.SvtAv1, 23, 30, 40, 21, 28, 37, 47)]
    [InlineData(VideoEncoder.Vp9, 25, 32, 38, 23, 30, 36, 42)]
    public void QualityHintsUseApproximateEncoderComparisons(VideoEncoder video, int high, int good, int smaller,
        int losslessEdge, int highEdge, int goodEdge, int smallerEdge)
    {
        Assert.Equal("high quality", ExportDialog.QualityHint(video, high));
        Assert.Equal("good quality", ExportDialog.QualityHint(video, good));
        Assert.Equal("smaller file, visible loss", ExportDialog.QualityHint(video, smaller));
        Assert.Equal("visually lossless, large file", ExportDialog.QualityHint(video, losslessEdge));
        Assert.Equal("high quality", ExportDialog.QualityHint(video, losslessEdge + 1));
        Assert.Equal("high quality", ExportDialog.QualityHint(video, highEdge));
        Assert.Equal("good quality", ExportDialog.QualityHint(video, highEdge + 1));
        Assert.Equal("good quality", ExportDialog.QualityHint(video, goodEdge));
        Assert.Equal("smaller file, visible loss", ExportDialog.QualityHint(video, goodEdge + 1));
        Assert.Equal("smaller file, visible loss", ExportDialog.QualityHint(video, smallerEdge));
        Assert.Equal("small file, low quality", ExportDialog.QualityHint(video, smallerEdge + 1));
    }

    [Fact]
    public void FormatRowsShareTwoColumnsWithContainerAndOutputBelowAudio() => OnSta(() =>
    {
        var dialog = Dialog(new AppSettings { SimpleMode = false });
        var grid = (Grid)dialog.FindName("FormatGrid");
        Assert.Equal(2, grid.ColumnDefinitions.Count);
        Assert.Equal(9, grid.RowDefinitions.Count);
        Assert.Equal("Video", ((TextBlock)dialog.FindName("VideoLabel")).Text);
        var audioPanel = (StackPanel)dialog.FindName("AudioPanel");
        Assert.Equal(5, Grid.GetRow(audioPanel));
        Assert.Same(dialog.FindName("AudioBox"), audioPanel.Children[0]);
        Assert.Equal(6, Grid.GetRow((UIElement)dialog.FindName("ContainerPanel")));
        Assert.Equal(7, Grid.GetRow((UIElement)((FrameworkElement)dialog.FindName("OutputBox")).Parent));
        var controls = grid.Children.Cast<FrameworkElement>().Where(e => Grid.GetColumn(e) == 1).ToArray();
        Assert.Equal(9, controls.Length);
        grid.Measure(new Size(680, double.PositiveInfinity));
        grid.Arrange(new Rect(new Point(0, 0), grid.DesiredSize));
        double left = controls[0].TranslatePoint(new Point(0, 0), grid).X;
        Assert.All(controls, c => Assert.Equal(left, c.TranslatePoint(new Point(0, 0), grid).X, 3));
        dialog.Close();
    });

    [Fact]
    public void OnlySelectedAudioEncoderOptionsAndHintsAreShown() => OnSta(() =>
    {
        var settings = new AppSettings { SimpleMode = false };
        settings.Export.Audio = AudioEncoder.FfmpegAac;
        var dialog = Dialog(settings);
        var audio = (ComboBox)dialog.FindName("AudioBox");
        var controls = new[] { (AudioEncoder.FfmpegAac, "AacBox"), (AudioEncoder.FdkAac, "FdkBox"),
            (AudioEncoder.Qaac, "QaacBox"), (AudioEncoder.Opus, "OpusBox"), (AudioEncoder.Vorbis, "VorbisBox"),
            (AudioEncoder.Mp3, "Mp3Box"), (AudioEncoder.Wav, "WavBitsBox") }
            .Select(pair => (Encoder: pair.Item1, Control: (FrameworkElement)dialog.FindName(pair.Item2))).ToArray();
        void Check() => Assert.All(controls, pair => Assert.Equal(
            audio.SelectedItem is ComboBoxItem item && (AudioEncoder)item.Tag == pair.Encoder ? Visibility.Visible : Visibility.Collapsed,
            ((UIElement)pair.Control.Parent).Visibility));
        Check();
        foreach (ComboBoxItem item in audio.Items)
        {
            audio.SelectedItem = item;
            Check();
            // Each hint lives in the same collapsed/visible row as its setting.
            var visible = controls.Where(pair => ((UIElement)pair.Control.Parent).Visibility == Visibility.Visible).ToArray();
            if ((AudioEncoder)item.Tag == AudioEncoder.Flac) Assert.Empty(visible);
            else Assert.Single(visible);
            if (((ComboBox)dialog.FindName("VideoBox")).Items.Count > 0)
                Assert.Equal((AudioEncoder)item.Tag, dialog.ReadSettings().Audio);
        }
        // Switching away and back keeps the per-encoder draft value.
        var aac = audio.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (AudioEncoder)i.Tag == AudioEncoder.FfmpegAac);
        if (aac != null)
        {
            audio.SelectedItem = aac;
            ((TextBox)dialog.FindName("AacBox")).Text = "256";
            audio.SelectedItem = audio.Items[audio.Items.Count - 1];
            audio.SelectedItem = aac;
            Assert.Equal("256", ((TextBox)dialog.FindName("AacBox")).Text);
        }
        dialog.Close();
    });

    [Fact]
    public void EncoderDropdownsContainExactlyTheAvailableChoices() => OnSta(() =>
    {
        var dialog = Dialog(new AppSettings { SimpleMode = false });
        var video = ((ComboBox)dialog.FindName("VideoBox")).Items.Cast<ComboBoxItem>().ToArray();
        var audio = ((ComboBox)dialog.FindName("AudioBox")).Items.Cast<ComboBoxItem>().ToArray();
        var bits = ((ComboBox)dialog.FindName("WavBitsBox")).Items.Cast<ComboBoxItem>().ToArray();
        Assert.All(video.Concat(audio).Concat(bits), item => Assert.True(item.IsEnabled));
        foreach (var encoder in Enum.GetValues<VideoEncoder>())
            Assert.Equal(FfmpegEncoders.Supports(Tools.Ffmpeg, VideoEncoding.Name(encoder)), video.Any(i => (VideoEncoder)i.Tag == encoder));
        foreach (int depth in new[] { 16, 24 })
            Assert.Equal(FfmpegEncoders.Supports(Tools.Ffmpeg, depth == 16 ? "pcm_s16le" : "pcm_s24le"), bits.Any(i => (int)i.Tag == depth));
        foreach (var encoder in Enum.GetValues<AudioEncoder>())
        {
            bool available = encoder switch
            {
                AudioEncoder.Qaac => Tools.Qaac != null,
                AudioEncoder.Wav => bits.Length > 0,
                _ => FfmpegEncoders.Supports(Tools.Ffmpeg, AudioEncoding.Name(new ExportSettings { Audio = encoder })!),
            };
            Assert.Equal(available, audio.Any(i => (AudioEncoder)i.Tag == encoder));
        }
        dialog.Close();
    });

    [Fact]
    public void AudioDropdownRestoresAvailablePreferencesAndFallsBackWithoutMutatingSettings() => OnSta(() =>
    {
        foreach (var encoder in Enum.GetValues<AudioEncoder>())
        {
            var settings = new AppSettings { SimpleMode = false };
            settings.Export.Type = ExportType.AudioOnly;
            settings.Export.Audio = encoder;
            string before = JsonSerializer.Serialize(settings.Export);
            var dialog = Dialog(settings);
            var audio = (ComboBox)dialog.FindName("AudioBox");
            var items = audio.Items.Cast<ComboBoxItem>().ToArray();
            var expected = new[] { encoder, AudioEncoder.Qaac, AudioEncoder.FdkAac, AudioEncoder.FfmpegAac }
                .Select(choice => items.FirstOrDefault(i => (AudioEncoder)i.Tag == choice)).FirstOrDefault(i => i != null)
                ?? items.FirstOrDefault();
            Assert.Same(expected, audio.SelectedItem);
            if (expected != null)
            {
                Assert.Equal((AudioEncoder)expected.Tag, dialog.ReadSettings().Audio);
                foreach (var item in items)
                {
                    audio.SelectedItem = item;
                    Assert.EndsWith(AudioEncoding.Extension((AudioEncoder)item.Tag), ((TextBox)dialog.FindName("OutputBox")).Text);
                }
            }
            audio.SelectedIndex = -1;
            Assert.Equal("No supported audio encoder is available.", Assert.Throws<InvalidOperationException>(() => dialog.ReadSettings()).Message);
            Assert.Equal(before, JsonSerializer.Serialize(settings.Export));
            dialog.Close();
        }
    });

    [Fact]
    public void UnavailableEncoderChoicesAreAbsentWithoutOverwritingPreferences() => OnSta(() =>
    {
        var previous = Tools.Settings;
        try
        {
            Tools.Settings = new AppSettings { FfmpegPath = Environment.ProcessPath! }; // Not ffmpeg: query fails.
            var settings = new AppSettings { SimpleMode = false };
            settings.Export.Video = VideoEncoder.AomAv1;
            string before = JsonSerializer.Serialize(settings.Export);
            var dialog = Dialog(settings);
            Assert.Empty(((ComboBox)dialog.FindName("VideoBox")).Items);
            var audio = (ComboBox)dialog.FindName("AudioBox");
            Assert.All(audio.Items.Cast<ComboBoxItem>(), item => Assert.Equal(AudioEncoder.Qaac, item.Tag));
            Assert.Equal(Tools.Qaac == null ? 0 : 1, audio.Items.Count);
            Assert.Empty(((ComboBox)dialog.FindName("WavBitsBox")).Items);
            Assert.Throws<InvalidOperationException>(() => dialog.ReadSettings());
            Assert.Equal(before, JsonSerializer.Serialize(settings.Export));
            dialog.Close();
        }
        finally { Tools.Settings = previous; }
    });

    [Theory]
    [InlineData(VideoEncoder.X264, AudioEncoder.FfmpegAac, VideoContainer.Mp4, "h264", "aac")]
    [InlineData(VideoEncoder.X264, AudioEncoder.FfmpegAac, VideoContainer.Mkv, "h264", "aac")]
    [InlineData(VideoEncoder.X265, AudioEncoder.FfmpegAac, VideoContainer.Mp4, "hevc", "aac")]
    [InlineData(VideoEncoder.X265, AudioEncoder.FfmpegAac, VideoContainer.Mkv, "hevc", "aac")]
    [InlineData(VideoEncoder.Vp9, AudioEncoder.FfmpegAac, VideoContainer.Mp4, "vp9", "aac")]
    [InlineData(VideoEncoder.SvtAv1, AudioEncoder.FfmpegAac, VideoContainer.Mp4, "av1", "aac")]
    [InlineData(VideoEncoder.SvtAv1, AudioEncoder.FfmpegAac, VideoContainer.Mkv, "av1", "aac")]
    [InlineData(VideoEncoder.AomAv1, AudioEncoder.FfmpegAac, VideoContainer.Mp4, "av1", "aac")]
    [InlineData(VideoEncoder.AomAv1, AudioEncoder.FfmpegAac, VideoContainer.Mkv, "av1", "aac")]
    [InlineData(VideoEncoder.X264, AudioEncoder.Opus, VideoContainer.Mp4, "h264", "opus")]
    [InlineData(VideoEncoder.X264, AudioEncoder.Opus, VideoContainer.Mkv, "h264", "opus")]
    [InlineData(VideoEncoder.X264, AudioEncoder.Vorbis, VideoContainer.Mp4, "h264", "vorbis")]
    [InlineData(VideoEncoder.X264, AudioEncoder.FdkAac, VideoContainer.Mkv, "h264", "aac")]
    public async Task RealExportsUseResolvedBuild(VideoEncoder video, AudioEncoder audio, VideoContainer container, string videoCodec, string audioCodec)
    {
        string? ffmpeg = Tools.Ffmpeg, probe = Tools.Ffprobe;
        string audioName = audio switch { AudioEncoder.Opus => "libopus", AudioEncoder.Vorbis => "libvorbis", AudioEncoder.FdkAac => "libfdk_aac", _ => "aac" };
        if (probe == null || !FfmpegEncoders.Supports(ffmpeg, VideoEncoding.Name(video)) || !FfmpegEncoders.Supports(ffmpeg, audioName))
        { output.WriteLine("SKIPPED: required tools/encoders unavailable"); return; }
        string dir = Path.Combine(Path.GetTempPath(), "avssplice-codecs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var p = new Project { Settings = new() { Width = 128, Height = 96, AudioRate = 44100 } };
            p.Timeline.Main.Add(new Segment { In = 0, Out = 11, EmptyColor = 0x456789 });
            var g = ScriptGenerator.Generate(p);
            Assert.Empty(g.Errors);
            string script = Path.Combine(dir, "test.avs");
            await File.WriteAllTextAsync(script, g.Text);
            var s = new ExportSettings { Video = video, Audio = audio, Container = container, Preset = "ultrafast", X265Preset = "ultrafast",
                SvtAv1Preset = 12, AomAv1Speed = 8, Vp9Speed = 8, ExtraArguments = "-metadata title=\"Export test\"" };
            s.OutputPath = Path.Combine(dir, "test" + VideoEncoding.Extension(s));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await new ExportRunner().RunAsync(ExportPlan.Build(s, script, dir, ffmpeg!, null), p.Settings.Fps.SecondsFor(g.FrameCount), cts.Token);
            var info = await new MediaProber(probe).ProbeAsync(s.OutputPath);
            Assert.Equal(videoCodec, info.VideoCodec);
            Assert.Equal(audioCodec, info.AudioCodec);
            Assert.Equal((128, 96), (info.Width, info.Height));
            Assert.Equal(audio == AudioEncoder.Opus ? 48000 : 44100, info.AudioRate);
            Assert.InRange(info.DurationSeconds, 0.39, 0.5);
            Assert.Contains(VideoEncoding.Extension(s) == ".mp4" ? "mp4" : "matroska", info.Container);
            var psi = new ProcessStartInfo(probe, ["-v", "error", "-count_frames", "-select_streams", "v:0", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", s.OutputPath])
                { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            await proc.WaitForExitAsync(cts.Token);
            Assert.Equal(0, proc.ExitCode);
            Assert.Equal("12", (await stdout).Trim());
            output.WriteLine($"{VideoEncoding.Name(video)} / {audioName}: {info}");
            Assert.Equal("", await stderr);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static ExportDialog Dialog(AppSettings settings) => new(settings,
        new ExportSource(() => (null, "not exporting"), 1, @"C:\video.mp4", 30), @"C:\unused-test-dir");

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
