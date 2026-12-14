// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AvsSplice.App;
using AvsSplice.App.Dialogs;
using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

[CollectionDefinition("Source loader", DisableParallelization = true)]
public class SourceLoaderCollection;

[Collection("Source loader")]
public class SourceLoaderTests(ITestOutputHelper output)
{
    // Script-generation cases only need a path, so fall back to a conventional one when the
    // plugin is not installed; runtime cases check that the resolved file really exists.
    private static string Plugin => TestSourceTools.Lsmash() ?? @"C:\plugins\LSMASHSource.dll";
    private static string? Probe => TestSourceTools.Ffprobe();
    private static GeneratorOptions Options => new() { LsmashPath = Plugin, Ffms2Path = "must-not-load.dll" };

    private static Project Project() => new() { Settings = new() { SourceLoader = SourceLoader.LSMASHWorks, Width = 320, Height = 240 } };
    private static MediaItem Video(Project p) {
        var m = new MediaItem { Id = "m1", Path = @"D:\media\test.mkv", Kind = MediaKind.Video,
            Info = new() { HasVideo = true, HasAudio = true, Width = 320, Height = 240, AudioRate = 48000, AudioChannels = 2,
                Fps = Rational.Fps30, DurationSeconds = 10, PixelFormat = "yuv420p" } };
        p.Media.Add(m);
        return m;
    }

    [Fact]
    public void LoaderPersistsAndOldProjectsDefaultToFfms2()
    {
        var p = Project();
        var copy = ProjectFile.Deserialize(ProjectFile.Serialize(p));
        Assert.Equal(SourceLoader.LSMASHWorks, copy.Settings.SourceLoader);
        Assert.Equal(SourceLoader.FFMS2, ProjectFile.Deserialize("{\"settings\":{}}").Settings.SourceLoader);
        Assert.Equal(SourceLoader.LSMASHWorks, Edits.MatchMedia(p.Settings, new()).SourceLoader);
        var app = JsonSerializer.Deserialize<AppSettings>(
            JsonSerializer.Serialize(new AppSettings { LsmashPath = Plugin, SourceLoader = SourceLoader.LSMASHWorks }))!;
        Assert.Equal(Plugin, app.LsmashPath);
        Assert.Equal(SourceLoader.LSMASHWorks, app.SourceLoader);
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{\"Volume\":0.5}")!.SourceLoader);
    }

    [Fact]
    public void SwitchingInvalidatesVideoCountsButPreservesEditsScriptsAndImages()
    {
        var p = new Project();
        var m = Video(p);
        m.FrameCount = 301; m.FrameCountFps = p.Settings.Fps;
        var script = new MediaItem { Id = "script", Path = "child.avs", Kind = MediaKind.Video, FrameCount = 100, FrameCountFps = p.Settings.Fps };
        p.Media.Add(script);
        Edits.AddSegment(p, m, 10, 200);
        var s = p.Settings.Clone(); s.SourceLoader = SourceLoader.LSMASHWorks;
        Edits.ApplySettings(p, s);
        Assert.Null(m.FrameCount);
        Assert.Null(m.FrameCountFps);
        Assert.Equal(100, script.FrameCount);
        Assert.Equal(10, p.Timeline.Main[0].In);
        Assert.Equal(200, p.Timeline.Main[0].Out);
        m.FrameCount = 299; m.FrameCountFps = s.Fps;
        Edits.ApplySettings(p, s.Clone());
        Assert.Equal(299, m.FrameCount);
    }

    [Fact]
    public void AllFileSourceRolesUseLsmashAndOnlySelectedPluginLoads()
    {
        var p = Project(); var m = Video(p);
        var audio = new MediaItem { Id = "m2", Path = @"D:\media\audio.wav", Kind = MediaKind.Audio,
            Info = new() { HasAudio = true, AudioRate = 48000, AudioChannels = 2, DurationSeconds = 10 } };
        p.Media.Add(audio);
        Edits.AddSegment(p, m, 0, 29);
        Edits.AddAudio(p, audio, 0);
        var o = Edits.AddOverlay(p, m, 0);
        o.Mask = OverlayMask.MaskClip; o.MaskMediaId = m.Id;
        var g = ScriptGenerator.Generate(p, Options);
        Assert.Empty(g.Errors);
        Assert.Contains($"LoadPlugin({AvsSyntax.Quote(Plugin)})", g.Text);
        Assert.Contains("avssplice_video_test = ProjectVideoSource", g.Text);
        Assert.Contains("avssplice_overlay_test = ProjectVideoSource", g.Text);
        Assert.Contains("avssplice_mask_test = ProjectVideoSource", g.Text);
        Assert.Contains("ProjectAudioSource(\"D:\\media\\test.mkv\", av_sync=true)", g.Text);
        Assert.Contains("ProjectAudioSource(\"D:\\media\\audio.wav\")", g.Text);
        Assert.DoesNotContain("FFVideoSource", g.Text);
        Assert.DoesNotContain("FFAudioSource", g.Text);
        Assert.DoesNotContain("must-not-load", g.Text);
        m.AudioReplacementId = audio.Id;
        Assert.Contains("# audio replaced by audio.wav", ScriptGenerator.Generate(p, Options).Text);
        Assert.Contains("LWLibavVideoSource", ScriptGenerator.GenerateMediaPreview(p, m, options: Options).Text);
    }

    [Fact]
    public void EmptyAndScriptOnlyProjectsStillLoadSelectedPlugin()
    {
        var p = Project(); Edits.AddBlankClip(p);
        Assert.Contains($"LoadPlugin({AvsSyntax.Quote(Plugin)})", ScriptGenerator.Generate(p, Options).Text);
        var m = Video(p); m.Path = "child.avs";
        Assert.Contains($"LoadPlugin({AvsSyntax.Quote(Plugin)})", ScriptGenerator.GenerateMediaPreview(p, m, options: Options).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectDialogPositionsLoaderAndPreservesItWhenHidden(bool simple)
    {
        Exception? error = null;
        var thread = new Thread(() => {
            try {
                var dialog = new ProjectSettingsDialog(new() { SourceLoader = SourceLoader.LSMASHWorks }, false, simple,
                    ffms2Available: true, lsmashAvailable: true);
                var box = (ComboBox)dialog.FindName("SourceLoaderBox");
                Assert.Equal(simple ? Visibility.Collapsed : Visibility.Visible, box.Visibility);
                var audioPanel = (FrameworkElement)((ComboBox)dialog.FindName("AudioRateBox")).Parent;
                Assert.Equal(Grid.GetRow((ComboBox)dialog.FindName("FpsBox")) + 1, Grid.GetRow(audioPanel));
                Assert.Equal(Grid.GetRow(audioPanel) + 1, Grid.GetRow(box));
                Assert.Equal(Grid.GetRow(box) + 1, Grid.GetRow((ComboBox)dialog.FindName("PixelTypeBox")));
                Assert.Equal("L-SMASH", ((ComboBoxItem)box.Items[1]).Content);
                // Even an accidental programmatic change of a hidden field must not overwrite it.
                box.SelectedIndex = 0;
                if (!simple) box.SelectedIndex = 1;
                foreach (UIElement field in ((Grid)dialog.FindName("FormatGrid")).Children)
                    Assert.Equal(simple && Grid.GetRow(field) is 2 or 3 or 4 or 5 or 7 or 8
                        ? Visibility.Collapsed : Visibility.Visible, field.Visibility);
                // DialogResult requires a shown modal window.
                dialog.Loaded += (_, _) => typeof(ProjectSettingsDialog).GetMethod("OnOk", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .Invoke(dialog, [dialog, new RoutedEventArgs()]);
                Assert.True(dialog.ShowDialog());
                Assert.Equal(SourceLoader.LSMASHWorks, dialog.Result.SourceLoader);
            } catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Theory]
    [InlineData(false, false, SourceLoader.FFMS2)]
    [InlineData(true, false, SourceLoader.FFMS2)]
    [InlineData(false, true, SourceLoader.LSMASHWorks)]
    [InlineData(true, true, SourceLoader.FFMS2)]
    public void NewProjectLoaderDefaultUsesLsmashOnlyWhenFfms2IsAbsent(bool ffms2, bool lsmash, SourceLoader expected) =>
        Assert.Equal(expected, Tools.DefaultSourceLoader(ffms2, lsmash));

    [Theory]
    [InlineData(true, true, null, SourceLoader.FFMS2)]
    [InlineData(true, true, SourceLoader.FFMS2, SourceLoader.FFMS2)]
    [InlineData(true, true, SourceLoader.LSMASHWorks, SourceLoader.LSMASHWorks)]
    [InlineData(false, true, SourceLoader.FFMS2, SourceLoader.LSMASHWorks)]
    [InlineData(true, false, SourceLoader.LSMASHWorks, SourceLoader.FFMS2)]
    [InlineData(false, false, SourceLoader.LSMASHWorks, SourceLoader.FFMS2)]
    public void NewProjectUsesLastLoaderOnlyWhileItIsAvailable(
        bool ffms2, bool lsmash, SourceLoader? preferred, SourceLoader expected) =>
        Assert.Equal(expected, Tools.DefaultSourceLoader(ffms2, lsmash, preferred));

    [Theory]
    [InlineData(true, true, SourceLoader.FFMS2, true, SourceLoader.FFMS2)]
    [InlineData(true, true, SourceLoader.LSMASHWorks, true, SourceLoader.LSMASHWorks)]
    [InlineData(true, false, SourceLoader.LSMASHWorks, false, SourceLoader.FFMS2)]
    [InlineData(false, true, SourceLoader.FFMS2, false, SourceLoader.LSMASHWorks)]
    [InlineData(false, false, SourceLoader.FFMS2, false, SourceLoader.FFMS2)]
    public void ProjectDialogFixesMissingLoaderToTheAvailablePlugin(
        bool ffms2Available, bool lsmashAvailable, SourceLoader initial, bool enabled, SourceLoader expected)
    {
        Exception? error = null;
        var thread = new Thread(() => {
            try {
                var dialog = new ProjectSettingsDialog(new() { SourceLoader = initial }, false,
                    ffms2Available: ffms2Available, lsmashAvailable: lsmashAvailable);
                var box = (ComboBox)dialog.FindName("SourceLoaderBox");
                Assert.Equal(enabled, box.IsEnabled);
                Assert.Equal(expected.ToString(), ((ComboBoxItem)box.SelectedItem).Tag);
            } catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    [Theory]
    [InlineData(true, true, true, true, false, null)]
    [InlineData(true, true, true, false, true, null)]
    [InlineData(false, true, true, true, true, "AviSynth+")]
    [InlineData(true, false, true, true, true, "FFmpeg")]
    [InlineData(true, true, false, true, true, "FFprobe")]
    [InlineData(true, true, true, false, false, "A source plugin")]
    public void StartupWarningNamesMissingRequirements(bool avs, bool ffmpeg, bool probe, bool ffms, bool lsmash, string? missing)
    {
        string? message = StartupRequirements.Message(avs, ffmpeg, probe, ffms, lsmash);
        if (missing == null) Assert.Null(message);
        else {
            Assert.Contains(missing, message);
            Assert.Contains("File → Options", message);
            Assert.DoesNotContain("qaac", message);
        }
    }

    [Fact]
    public void StartupWarningListsAllMissingComponentsTogether()
    {
        string message = StartupRequirements.Message(false, false, false, false, false)!;
        foreach (string name in new[] { "AviSynth+", "FFmpeg", "FFprobe", "FFMS2 or L-SMASH" }) Assert.Contains(name, message);
    }

    [Fact]
    public void StartupProbeAcceptsInstalledAviSynth() => Assert.True(StartupRequirements.AvisynthAvailable());

    [Fact]
    public void PluginDiscoveryIncludesPathLsmashX64AndExplicitOverride()
    {
        var saved = Tools.Settings;
        var path = Environment.GetEnvironmentVariable("PATH");
        string root = Path.Combine(Path.GetTempPath(), "AvsSplice-loader-" + Guid.NewGuid().ToString("N"));
        string dll = Path.Combine(root, "lsmash", "x64", "LSMASHSource.dll");
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(dll)!); File.WriteAllText(dll, "test");
            Environment.SetEnvironmentVariable("PATH", root);
            Tools.Settings = new();
            Assert.Equal(dll, Tools.Lsmash);
            Assert.Equal(Tools.DefaultSourceLoader(Tools.Ffms2 != null, true), Tools.DefaultProjectSettings().SourceLoader);
            File.WriteAllText(Path.Combine(root, "ffms2.dll"), "test");
            Tools.Refresh(); // lookups are memoized; a newly installed plugin needs a refresh
            Assert.Equal(SourceLoader.FFMS2, Tools.DefaultProjectSettings().SourceLoader);
            Tools.Settings.SourceLoader = SourceLoader.LSMASHWorks;
            Assert.Equal(SourceLoader.LSMASHWorks, Tools.DefaultProjectSettings().SourceLoader);
            Tools.Settings.SourceLoader = SourceLoader.FFMS2;
            Assert.Equal(SourceLoader.FFMS2, Tools.DefaultProjectSettings().SourceLoader);
            string explicitDll = Path.Combine(root, "custom.dll"); File.WriteAllText(explicitDll, "test");
            Tools.Settings.LsmashPath = explicitDll;
            Assert.Equal(explicitDll, Tools.Lsmash);
        } finally {
            Tools.Settings = saved; Environment.SetEnvironmentVariable("PATH", path); Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LsmashTimelineWorksThroughPreviewHostAndFfmpegExport()
    {
        string? path = MediaPath("essendon-simulated-kiosk.mp4");
        string? ffmpeg = TestSourceTools.Ffmpeg();
        if (!File.Exists(path) || !File.Exists(Plugin) || !File.Exists(Probe) || !File.Exists(ffmpeg)) {
            output.WriteLine("SKIPPED: media/tools unavailable"); return;
        }
        var p = Project();
        var m = new MediaItem { Id = "m1", Path = path!, Kind = MediaKind.Video, Info = await new MediaProber(Probe!).ProbeAsync(path!) };
        p.Media.Add(m);
        Edits.AddSegment(p, m, 100, 129);
        var overlay = Edits.AddOverlay(p, m, 5, 10);
        overlay.Width = 80; overlay.Height = 60;
        overlay.Mask = OverlayMask.MaskClip; overlay.MaskMediaId = m.Id;
        Edits.AddText(p, 0, 30, "L-SMASH");
        var g = ScriptGenerator.Generate(p, Options);
        Assert.Empty(g.Errors);
        string dir = Path.Combine(Path.GetTempPath(), "AvsSplice-lsmash-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string script = Path.Combine(dir, "timeline.avs"); File.WriteAllText(script, g.Text);
            using (var client = AvsSplice.FrameServer.FrameServerClient.Start(Path.Combine(AppContext.BaseDirectory, "AvsSplice.Host.exe"))) {
                var info = client.Open(script);
                Assert.Equal(30, info.FrameCount);
                byte[] frame = new byte[info.FrameBytes];
                foreach (int n in new[] { 0, 5, 14, 29, 5 }) Assert.Equal(n, client.GetFrame(n, frame));
                float[] samples = new float[128 * info.AudioChannels];
                Assert.Equal(128, client.GetAudio(0, 128, samples));
            }
            var settings = new AvsSplice.Core.Export.ExportSettings {
                OutputPath = Path.Combine(dir, "out.mp4"), Preset = "ultrafast", Audio = AvsSplice.Core.Export.AudioEncoder.FfmpegAac
            };
            await new AvsSplice.Core.Export.ExportRunner().RunAsync(
                AvsSplice.Core.Export.ExportPlan.Build(settings, script, dir, ffmpeg!, ""), 1, CancellationToken.None);
            var exported = await new MediaProber(Probe!).ProbeAsync(settings.OutputPath);
            Assert.Equal("h264", exported.VideoCodec); Assert.Equal("aac", exported.AudioCodec);
            Assert.Equal((320, 240), (exported.Width, exported.Height));
            Assert.InRange(exported.DurationSeconds, 0.95, 1.1);
        } finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task DelayedVideoAudioHasLeadingSilenceAndMatchesSyncedDecoder()
    {
        string? path = MediaPath("variableFPS-withAud.mkv");
        if (!File.Exists(path) || !File.Exists(Plugin) || !File.Exists(Probe)) {
            output.WriteLine("SKIPPED: delayed-audio media/tools unavailable"); return;
        }
        var p = Project();
        var m = new MediaItem { Id = "m1", Path = path!, Kind = MediaKind.Video, Info = await new MediaProber(Probe!).ProbeAsync(path!) };
        p.Media.Add(m);
        using var env = new ScriptEnvironment();
        using var preview = env.Eval(ScriptGenerator.GenerateMediaPreview(p, m, options: Options).Text);
        using var synced = env.Eval($"LWLibavAudioSource({AvsSyntax.Quote(path!)}, av_sync=true).ConvertAudioToFloat()");
        using var unsynced = env.Eval($"LWLibavAudioSource({AvsSyntax.Quote(path!)}).ConvertAudioToFloat()");
        Assert.True(synced.Info.NumAudioSamples > unsynced.Info.NumAudioSamples);
        byte[] expected = new byte[128 * synced.BytesPerAudioFrame];
        byte[] actual = new byte[128 * preview.BytesPerAudioFrame];
        foreach (long start in new[] { 0L, 48000L, synced.Info.NumAudioSamples / 2 }) {
            synced.GetAudio(start, 128, expected); preview.GetAudio(start, 128, actual);
            Assert.Equal(expected, actual);
        }
        preview.GetAudio(0, 128, actual); Assert.All(actual, b => Assert.Equal((byte)0, b));
    }

    private static string? MediaPath(string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AvsSplice.slnx"))) return Path.Combine(d.FullName, "vids", file);
        return null;
    }

    [Theory]
    [InlineData("noaudio-low-res-clip.mp4")]
    [InlineData("essendon-simulated-kiosk.mp4")]
    [InlineData("variableFPS-withAud.mkv")]
    [InlineData("fraps1440p.avi")]
    [InlineData("mono.wav")]
    [InlineData("audio-only.m4a")]
    public async Task InstalledLsmashDecodesNormalizedSourcesAndRandomSeeks(string file)
    {
        string? path = MediaPath(file);
        if (!File.Exists(path) || !File.Exists(Plugin) || !File.Exists(Probe)) { output.WriteLine("SKIPPED: media/plugin/probe unavailable"); return; }
        var p = Project(); p.Settings.Fps = new(30000, 1001);
        var info = await new MediaProber(Probe!).ProbeAsync(path!);
        var m = new MediaItem { Id = "m1", Path = path!, Kind = MediaProber.GuessKind(path!, info), Info = info };
        p.Media.Add(m);
        var g = ScriptGenerator.GenerateMediaPreview(p, m, options: Options);
        output.WriteLine(g.Text);
        using var env = new ScriptEnvironment(); using var clip = env.Eval(g.Text);
        Assert.Equal(p.Settings.AudioRate, clip.Info.AudioSamplesPerSecond);
        Assert.Equal(p.Settings.AudioChannels, clip.Info.NChannels);
        Assert.True(clip.IsFloatAudio);
        Assert.Equal(p.Settings.Fps.Num * clip.Info.FpsDenominator, p.Settings.Fps.Den * clip.Info.FpsNumerator);
        if (m.Kind == MediaKind.Video) {
            Assert.Equal(p.Settings.Width, clip.Info.Width); Assert.Equal(p.Settings.Height, clip.Info.Height);
            Assert.InRange(clip.Info.NumFrames, g.FrameCount - 3, g.FrameCount + 3);
            using var rgb = env.Invoke("ConvertToRGB32", clip, ("matrix", "Rec601"));
            byte[] buffer = new byte[rgb.Info.Width * rgb.Info.Height * 4];
            foreach (int frame in new[] { 0, rgb.Info.NumFrames - 1, rgb.Info.NumFrames / 2, 0 })
                rgb.CopyFrameBgra(frame, buffer, rgb.Info.Width * 4);
            if (info.HasAudio) {
                double audioSeconds = clip.Info.NumAudioSamples / (double)clip.Info.AudioSamplesPerSecond;
                Assert.InRange(audioSeconds - p.Settings.Fps.SecondsFor(clip.Info.NumFrames), -0.15, 0.15);
            }
        }
        byte[] audioBuffer = new byte[128 * clip.BytesPerAudioFrame];
        clip.GetAudio(0, 128, audioBuffer);
        clip.GetAudio(clip.Info.NumAudioSamples / 2, 128, audioBuffer);
    }
}
