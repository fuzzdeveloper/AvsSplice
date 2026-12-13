// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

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
public class VideoOnlyExportTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(VideoEncoder.X264, false, VideoContainer.Mp4, ".mp4")]
    [InlineData(VideoEncoder.X265, false, VideoContainer.Mkv, ".mkv")]
    [InlineData(VideoEncoder.Vp9, false, VideoContainer.Mp4, ".mkv")]
    [InlineData(VideoEncoder.Vp9, true, VideoContainer.Mp4, ".mkv")]
    [InlineData(VideoEncoder.SvtAv1, false, VideoContainer.Mp4, ".mp4")]
    [InlineData(VideoEncoder.AomAv1, false, VideoContainer.Mp4, ".mp4")]
    public void PlanOmitsAudioAndIgnoresHiddenAudioSettings(VideoEncoder video, bool twoPass, VideoContainer container, string extension)
    {
        foreach (var audio in Enum.GetValues<AudioEncoder>())
        {
            var s = new ExportSettings { Type = ExportType.VideoOnly, Video = video, Vp9TwoPass = twoPass,
                Container = container, Audio = audio, AacBitrateKbps = -1, FdkVbr = -1, QaacTvbr = -1,
                OpusBitrateKbps = -1, VorbisQuality = -99, Mp3BitrateKbps = -1, WavBits = -1,
                OutputPath = "out" + extension, ExtraArguments = "-metadata title=Video" };
            Assert.Equal(extension, ExportPlan.Extension(s));
            var steps = ExportPlan.Build(s, "range.avs", "temp", "ffmpeg.exe", null);
            Assert.Equal(twoPass ? 2 : 1, steps.Count);
            foreach (var step in steps)
            {
                Assert.Equal("ffmpeg.exe", step.Exe);
                Assert.Contains("range.avs", step.Args);
                Assert.Contains("0:v:0", step.Args);
                Assert.Contains("-an", step.Args);
                Assert.DoesNotContain("-c:a", step.Args);
                Assert.DoesNotContain(step.Args, arg => arg.Contains(":a:") || arg.Contains("export-audio"));
            }
            Assert.Equal(s.OutputPath, steps[^1].Args[^1]);
            Assert.Contains("title=Video", steps[^1].Args);
            Assert.Equal(container, s.Container);
        }
    }

    [Fact]
    public void AdvancedTypeSwitchHidesAudioAndRestoresChoices() => OnSta(() =>
    {
        var settings = new AppSettings { SimpleMode = false };
        settings.Export.Type = ExportType.VideoOnly;
        settings.Export.Audio = AudioEncoder.Flac;
        var dialog = Dialog(settings);
        var type = (ComboBox)dialog.FindName("TypeBox");
        var audio = (ComboBox)dialog.FindName("AudioBox");
        var video = (ComboBox)dialog.FindName("VideoBox");
        // Make this control test independent of installed encoder availability.
        audio.Items.Add(new ComboBoxItem { Content = "Test AAC", Tag = AudioEncoder.FfmpegAac });
        audio.SelectedIndex = audio.Items.Count - 1;
        video.Items.Add(new ComboBoxItem { Content = "Test x264", Tag = VideoEncoder.X264 });
        video.SelectedIndex = video.Items.Count - 1;
        Assert.Equal(new[] { "Video + audio", "Video only", "Audio only" },
            type.Items.Cast<ComboBoxItem>().Select(i => (string)i.Content));
        Assert.Equal(1, type.SelectedIndex);
        foreach (string name in new[] { "AudioLabel", "AudioPanel", "AacOptions" })
            Assert.Equal(Visibility.Collapsed, ((UIElement)dialog.FindName(name)).Visibility);
        foreach (string name in new[] { "VideoPanel", "QualityPanel", "PresetPanel", "TunePanel", "ContainerPanel" })
            Assert.Equal(Visibility.Visible, ((UIElement)dialog.FindName(name)).Visibility);
        ((TextBox)dialog.FindName("AacBox")).Text = "invalid";
        Assert.Equal(ExportType.VideoOnly, dialog.ReadSettings().Type);
        audio.SelectedIndex = -1;
        Assert.Equal(ExportType.VideoOnly, dialog.ReadSettings().Type);
        type.SelectedIndex = 0;
        Assert.Equal(Visibility.Visible, ((UIElement)dialog.FindName("AudioPanel")).Visibility);
        Assert.Throws<InvalidOperationException>(() => dialog.ReadSettings());
        audio.SelectedIndex = audio.Items.Count - 1;
        Assert.Equal(Visibility.Visible, ((UIElement)dialog.FindName("AacOptions")).Visibility);
        Assert.Equal("invalid", ((TextBox)dialog.FindName("AacBox")).Text);
        ((TextBox)dialog.FindName("AacBox")).Text = "256";
        Assert.Equal(256, dialog.ReadSettings().AacBitrateKbps);
        type.SelectedIndex = 2;
        Assert.Equal(ExportType.AudioOnly, dialog.ReadSettings().Type);
        Assert.Equal(Visibility.Collapsed, ((UIElement)dialog.FindName("VideoPanel")).Visibility);
        type.SelectedIndex = 1;
        var s = dialog.ReadSettings();
        Assert.Equal(ExportType.VideoOnly, dialog.RememberSettings(s).Type);
        Assert.Equal(s.Type, JsonSerializer.Deserialize<ExportSettings>(JsonSerializer.Serialize(s.Clone()))!.Type);
        dialog.Close();
    });

    [Fact]
    public void VideoOnlyIgnoresAudioContainerPolicyButVp9StillForcesMkv() => OnSta(() =>
    {
        var settings = new AppSettings { SimpleMode = false };
        settings.Export.Type = ExportType.VideoOnly;
        settings.Export.Audio = AudioEncoder.Flac;
        var dialog = Dialog(settings);
        var audio = (ComboBox)dialog.FindName("AudioBox");
        audio.Items.Add(new ComboBoxItem { Content = "Test FLAC", Tag = AudioEncoder.Flac });
        audio.SelectedIndex = audio.Items.Count - 1;
        var container = (ComboBox)dialog.FindName("ContainerBox");
        Assert.True(container.IsEnabled);
        Assert.EndsWith(".mp4", ((TextBox)dialog.FindName("OutputBox")).Text);
        ((ComboBox)dialog.FindName("TypeBox")).SelectedIndex = 0;
        Assert.False(container.IsEnabled);
        Assert.EndsWith(".mkv", ((TextBox)dialog.FindName("OutputBox")).Text);
        ((ComboBox)dialog.FindName("TypeBox")).SelectedIndex = 1;
        Assert.True(container.IsEnabled);
        var video = (ComboBox)dialog.FindName("VideoBox");
        video.Items.Add(new ComboBoxItem { Content = "Test VP9", Tag = VideoEncoder.Vp9 });
        video.SelectedIndex = video.Items.Count - 1;
        Assert.False(container.IsEnabled);
        Assert.Equal(Visibility.Visible, ((UIElement)dialog.FindName("Vp9TwoPassBox")).Visibility);
        Assert.EndsWith(".mkv", ((TextBox)dialog.FindName("OutputBox")).Text);
        dialog.Close();
    });

    [Fact]
    public void SimpleModeStillExportsVideoAndAudioAndPreservesAdvancedPreference() => OnSta(() =>
    {
        var settings = new AppSettings { SimpleMode = true };
        settings.Export.Type = ExportType.VideoOnly;
        var dialog = Dialog(settings);
        Assert.Equal(Visibility.Collapsed, ((UIElement)dialog.FindName("TypeBox")).Visibility);
        Assert.Equal(ExportType.Video, dialog.ReadSettings().Type);
        Assert.Equal(ExportType.VideoOnly, dialog.RememberSettings(dialog.ReadSettings()).Type);
        dialog.Close();
    });

    [Theory]
    [InlineData(VideoEncoder.X264, false)]
    [InlineData(VideoEncoder.Vp9, true)]
    public async Task RealExportHasVideoOnlyAndHonoursRange(VideoEncoder video, bool twoPass)
    {
        if (Tools.Ffprobe == null || !FfmpegEncoders.Supports(Tools.Ffmpeg, VideoEncoding.Name(video)))
        { output.WriteLine("SKIPPED: required tools/encoder unavailable"); return; }
        string dir = Path.Combine(Path.GetTempPath(), "avssplice-video-only-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var project = new Project { Settings = new() { Width = 128, Height = 96 } };
            project.Timeline.Main.Add(new Segment { In = 0, Out = 29, BlankColor = 0x456789 });
            var generated = ScriptGenerator.Generate(project);
            Assert.Empty(generated.Errors);
            string script = Path.Combine(dir, "source.avs"), rangeScript = Path.Combine(dir, "range.avs");
            await File.WriteAllTextAsync(script, generated.Text);
            var range = ExportRange.FromInclusive(5, 16, generated.FrameCount);
            await File.WriteAllTextAsync(rangeScript, range.Script(script));
            var s = new ExportSettings { Type = ExportType.VideoOnly, Video = video, Vp9TwoPass = twoPass,
                Preset = "ultrafast", Vp9Speed = 8 };
            s.OutputPath = Path.Combine(dir, "video" + ExportPlan.Extension(s));
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await new ExportRunner().RunAsync(ExportPlan.Build(s, rangeScript, dir, Tools.Ffmpeg!, null), 0.4, cts.Token);
            var info = await new MediaProber(Tools.Ffprobe!).ProbeAsync(s.OutputPath);
            Assert.Equal(video == VideoEncoder.X264 ? "h264" : "vp9", info.VideoCodec);
            Assert.True(string.IsNullOrEmpty(info.AudioCodec));
            Assert.Equal(0, info.AudioRate);
            Assert.InRange(info.DurationSeconds, 0.39, 0.41);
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
