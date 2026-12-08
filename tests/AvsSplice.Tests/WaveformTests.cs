// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO;
using AvsSplice.App.Preview;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class WaveformTests
{
    [Fact]
    public void FromPcmS16Le_BucketsPeaksAndDetectsSilence()
    {
        // 2 buckets at 100 peaks/sec, 8000 Hz => 80 samples/bucket.
        var samples = new short[160];
        samples[10] = 16384;     // half scale in bucket 0
        samples[100] = -32768;   // full scale (short.MinValue) in bucket 1
        byte[] bytes = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);

        var data = WaveformData.FromPcmS16Le(new MemoryStream(bytes));
        Assert.Equal(2, data.Peaks.Length);
        Assert.True(data.HasSignal);
        Assert.True(data.Peaks[0] > 0 && data.Peaks[0] < data.Peaks[1]);
        Assert.Equal(255, data.Peaks[1]);
        Assert.Equal(data.Peaks[0] / 255.0, data.PeakInRange(0.0, 0.005), 4);
        Assert.Equal(1.0, data.PeakInRange(0.0, 0.02), 4);

        var silence = WaveformData.FromPcmS16Le(new MemoryStream(new byte[320]));
        Assert.False(silence.HasSignal);
        Assert.Equal(0, silence.PeakInRange(0, 1));
    }

    [Fact]
    public void BuildFfmpegArgs_ForcesAvisynthFormatForScriptsOnly()
    {
        var mediaArgs = WaveformExtractor.BuildFfmpegArgs(@"C:\clips\a.mp4", isAviSynthScript: false);
        Assert.DoesNotContain("avisynth", mediaArgs);
        int iIdx = mediaArgs.ToList().IndexOf("-i");
        Assert.True(iIdx >= 0 && mediaArgs[iIdx + 1] == @"C:\clips\a.mp4");

        var avsArgs = WaveformExtractor.BuildFfmpegArgs(@"C:\clips\group.avs", isAviSynthScript: true).ToList();
        int fIdx = avsArgs.IndexOf("-f");
        int avsI = avsArgs.IndexOf("-i");
        Assert.True(fIdx >= 0 && avsArgs[fIdx + 1] == "avisynth");
        Assert.True(fIdx < avsI && avsArgs[avsI + 1] == @"C:\clips\group.avs");
    }

    [Fact]
    public void AudioResolution_RespectsHasAudioAndReplacementAndGroups()
    {
        var p = new Project();
        var silentVid = new MediaItem { Id = "m1", Kind = MediaKind.Video, Info = new MediaInfo { HasVideo = true, HasAudio = false } };
        var audibleVid = new MediaItem { Id = "m2", Kind = MediaKind.Video, Info = new MediaInfo { HasVideo = true, HasAudio = true } };
        var img = new MediaItem { Id = "m3", Kind = MediaKind.Image, Info = new MediaInfo { HasVideo = true, HasAudio = false } };
        var aud = new MediaItem { Id = "m4", Kind = MediaKind.Audio, Info = new MediaInfo { HasAudio = true } };
        p.Media.AddRange([silentVid, audibleVid, img, aud]);

        Assert.Null(WaveformCache.ResolveAudioMedia(p, silentVid));
        Assert.Same(audibleVid, WaveformCache.ResolveAudioMedia(p, audibleVid));
        Assert.Null(WaveformCache.ResolveAudioMedia(p, img));
        Assert.Same(aud, WaveformCache.ResolveAudioMedia(p, aud));

        // Replacing audio on a silent video makes it resolve to the replacement audio.
        silentVid.AudioReplacementId = aud.Id;
        Assert.Same(aud, WaveformCache.ResolveAudioMedia(p, silentVid));

        // Group audio detection: silent group vs group with audio clip vs nested audible group.
        var silentGroup = new Group { Id = "g1" };
        silentGroup.Content.Main.Add(new Segment { Id = "s1", MediaId = img.Id, In = 0, Out = 29 });
        p.Groups.Add(silentGroup);
        Assert.False(WaveformCache.GroupHasAnyAudio(p, silentGroup));

        var audioGroup = new Group { Id = "g2" };
        audioGroup.Content.Main.Add(new Segment { Id = "s2", MediaId = img.Id, In = 0, Out = 29 });
        audioGroup.Content.Audio.Add(new AudioClip { Id = "a1", MediaId = aud.Id, Start = 0, In = 0, Out = 29 });
        p.Groups.Add(audioGroup);
        Assert.True(WaveformCache.GroupHasAnyAudio(p, audioGroup));

        var outer = new Group { Id = "g3" };
        outer.Content.Main.Add(new Segment { Id = "s3", GroupId = audioGroup.Id, In = 0, Out = 29 });
        p.Groups.Add(outer);
        Assert.True(WaveformCache.GroupHasAnyAudio(p, outer));
    }

    [Fact]
    public async Task Extractor_ExtractsRealMediaAudioAndGroupScriptWithBundledFfmpeg()
    {
        string? repo = FindRepoRoot();
        string ffmpeg = repo != null ? Path.Combine(repo, "installer-extras", "tools", "ffmpeg.exe") : "";
        string vids = repo != null ? Path.Combine(repo, "vids") : "";
        string video = Path.Combine(vids, "essendon-simulated-kiosk.mp4");
        string audioOnly = Path.Combine(vids, "audio-only.m4a");
        string noAudio = Path.Combine(vids, "noaudio-low-res-clip.mp4");
        string groupedProject = Path.Combine(vids, "testproject-grouped.avsproj");
        if (!File.Exists(ffmpeg) || !File.Exists(video) || !File.Exists(audioOnly) || !File.Exists(noAudio) || !File.Exists(groupedProject))
            return;

        // Video with audio
        var vidWave = await WaveformExtractor.ExtractAsync(ffmpeg, video, isAviSynthScript: false);
        Assert.NotNull(vidWave);
        Assert.True(vidWave!.HasSignal);
        Assert.True(vidWave.DurationSeconds > 30);

        // Audio-only clip
        var audWave = await WaveformExtractor.ExtractAsync(ffmpeg, audioOnly, isAviSynthScript: false);
        Assert.NotNull(audWave);
        Assert.True(audWave!.HasSignal);
        Assert.True(audWave.DurationSeconds > 15);

        // Video without audio returns null (no audio stream)
        var silentWave = await WaveformExtractor.ExtractAsync(ffmpeg, noAudio, isAviSynthScript: false);
        Assert.Null(silentWave);

        // Collapsed group subscript fed with -f avisynth
        var project = AvsSplice.Core.ProjectFile.Load(groupedProject);
        var opts = TestSourceTools.Discover();
        var groupWithAudio = project.Groups.First(g => WaveformCache.GroupHasAnyAudio(project, g));
        var gen = ScriptGenerator.GenerateGroup(project, groupWithAudio, opts);
        Assert.Empty(gen.Errors);
        Assert.True(gen.FrameCount > 0);

        string tempAvs = Path.Combine(Path.GetTempPath(), $"avssplice-wave-{Guid.NewGuid():N}.avs");
        try
        {
            await File.WriteAllTextAsync(tempAvs, gen.Text);
            var grpWave = await WaveformExtractor.ExtractAsync(ffmpeg, tempAvs, isAviSynthScript: true);
            Assert.NotNull(grpWave);
            Assert.True(grpWave!.HasSignal);
            double expectedSec = project.Settings.Fps.SecondsFor(gen.FrameCount);
            Assert.InRange(grpWave.DurationSeconds, expectedSec - 0.2, expectedSec + 0.2);
        }
        finally
        {
            try { File.Delete(tempAvs); } catch { }
        }
    }

    [Fact]
    public async Task Cache_ExtractsMediaAndGroupUsingProjectWorkingDirectory()
    {
        string? ffmpeg = AvsSplice.App.Tools.Ffmpeg;
        if (ffmpeg == null) return;
        string dir = Path.Combine(Path.GetTempPath(), $"avssplice-wave-cache-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "tone.wav");
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write("RIFF"u8); writer.Write(36 + 16000); writer.Write("WAVEfmt "u8);
                writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(8000); writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(16000);
                for (int i = 0; i < 8000; i++) writer.Write((short)(16000 * Math.Sin(i * 0.3)));
            }
            var project = new Project();
            project.Settings.AudioRate = 8000;
            project.Settings.AudioChannels = 1;
            var media = new MediaItem { Id = "m1", Path = path, Kind = MediaKind.Audio };
            project.Media.Add(media);
            var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            string projectDir = Path.Combine(dir, "project");
            Directory.CreateDirectory(projectDir);
            File.WriteAllText(Path.Combine(projectDir, "relative-marker.txt"), "test");
            using var cache = new WaveformCache(dir, () => ffmpeg, TestSourceTools.Discover,
                () => updated.TrySetResult(), () => projectDir);
            Assert.Null(cache.GetMediaWaveform(project, media));
            await updated.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var wave = cache.GetMediaWaveform(project, media);
            Assert.NotNull(wave);
            Assert.True(wave.HasSignal);
            Assert.InRange(wave.DurationSeconds, 0.99, 1.01);

            // Group scripts live in the temp folder, but custom code must resolve paths from
            // the project folder (which need not be the media folder either).
            project.CustomCodeStart = "Assert(Exist(\"relative-marker.txt\"), \"Wrong waveform working directory\")";
            var group = new Group { Id = "g1" };
            group.Content.Main.Add(new Segment { Id = "s1", EmptyColor = 0, In = 0, Out = 29 });
            group.Content.Audio.Add(new AudioClip { Id = "a1", MediaId = media.Id, In = 0, Out = 29 });
            project.Groups.Add(group);
            project.Timeline.Main.Add(new Segment { Id = "s2", GroupId = group.Id, In = 0, Out = 29 });
            var generated = ScriptGenerator.GenerateGroup(project, group, TestSourceTools.Discover());
            Assert.Empty(generated.Errors);
            cache.SyncTimeline(project, project.Timeline);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (cache.GetGroupWaveform(project, group) == null)
                await Task.Delay(50, timeout.Token);
            Assert.True(cache.GetGroupWaveform(project, group)!.HasSignal);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    private static string? FindRepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AvsSplice.slnx"))) return d.FullName;
        return null;
    }
}
