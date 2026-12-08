// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public sealed class ScriptMediaTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("AvsSpliceScriptMedia").FullName;

    [Fact]
    public void ScriptClips_CanBeTrimmedAndJoined_WithNativeAudioAndSilence()
    {
        Write("picture.avsi", "BlankClip(length=12, width=80, height=48, pixel_type=\"YV12\", fps=24, audio_rate=44100, channels=1, color=$FF0000)");
        var first = Source("café.AVS", "Import(\"picture.avsi\")\nAudioDub(last, Tone(length=0.5, channels=1, samplerate=44100))", true);
        var second = Source("silent.avs", "avssplice_script_caf = 123\nBlankClip(length=12, width=80, height=48, pixel_type=\"RGB32\", fps=24, audio_rate=0, color=$0000FF)");
        second.Id = "m2";
        var project = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 }, Media = [first, second] };
        project.Timeline.Main.Add(new Segment { MediaId = first.Id, In = 2, Out = 9, Crop = new() { Left = 1, Top = 1 } });
        project.Timeline.Main.Add(new Segment { MediaId = second.Id, In = 1, Out = 4 });

        string projectPath = Path.Combine(_dir, "outer.avsproj");
        ProjectFile.Save(project, projectPath);
        project = ProjectFile.Load(projectPath);
        var g = ScriptGenerator.Generate(project);
        Assert.Empty(g.Errors);
        Assert.Contains("function ProjectVideoSource", g.Text);
        Assert.Contains("function ProjectAudioSource", g.Text);
        Assert.DoesNotContain("= ProjectVideoSource(", g.Text);
        Assert.DoesNotContain("= ProjectAudioSource(", g.Text);

        using var env = new ScriptEnvironment();
        using var preview = env.Eval(ScriptGenerator.GenerateMediaPreview(project, project.Media[0]).Text);
        Assert.Equal(15, preview.Info.NumFrames);
        string scriptPath = Write("outer.avs", g.Text);
        using var clip = env.Eval($"Import({AvsSyntax.Quote(scriptPath)}, utf8=true)");
        Assert.Equal(12, clip.Info.NumFrames);
        Assert.Equal(96, clip.Info.Width);
        Assert.Equal(64, clip.Info.Height);
        Assert.Equal(project.Settings.AudioRate, clip.Info.AudioSamplesPerSecond);
        Assert.Equal(project.Settings.AudioChannels, clip.Info.NChannels);
        Assert.True(clip.IsFloatAudio);
        Assert.True(IsColor(clip, 0, 2)); // Red
        Assert.True(IsColor(clip, 8, 0)); // Blue
        Assert.True(HasSound(clip, 0));
        Assert.False(HasSound(clip, 8L * project.Settings.AudioRate / 30));
    }

    [Fact]
    public void GeneratedScript_CanItselfBeUsedAsAnOverlayAndAudioSource()
    {
        var source = Source("green.avs", "return AudioDub(BlankClip(length=12, width=80, height=48, fps=24, color=$00FF00), Tone(length=0.5, channels=1, samplerate=44100))", true);
        var inner = new Project { Settings = new() { Width = 80, Height = 48, Fps = new(24, 1), AudioRate = 44100, AudioChannels = 1 }, Media = [source] };
        inner.Timeline.Main.Add(new Segment { MediaId = source.Id, Out = 11 });
        var child = Source("child.avs", ScriptGenerator.Generate(inner).Text, true);
        var outer = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 }, Media = [child] };
        outer.Timeline.Audio.Add(new AudioClip { MediaId = child.Id, Out = 14 });
        outer.Timeline.Overlays.Add(new OverlayItem { Id = "o1", Kind = OverlayKind.Media, MediaId = child.Id, Length = 15 });
        var g = ScriptGenerator.Generate(outer);
        Assert.Empty(g.Errors);
        Assert.Single(g.Text.Split('\n'), line => line.StartsWith("avssplice_script_child = avssplice_import_source("));

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        Assert.Equal(15, clip.Info.NumFrames);
        Assert.True(IsColor(clip, 14, 1)); // Green
        Assert.True(HasSound(clip, 0));
    }

    [Theory]
    [InlineData(0x3F)] // 5.1 back
    [InlineData(0x60F)] // 5.1 side
    [InlineData(0)] // unlabelled six-channel source: keep the previous extraction
    public void SurroundToStereo_UsesDecodedSpeakerLayout(int mask)
    {
        var media = Source("surround.avs", $$"""
            t = Tone(length=0.5, channels=1, samplerate=44100)
            a = MergeChannels(t.Amplify(0.1), t.Amplify(0.2), t.Amplify(0.5), t, t.Amplify(0.3), t.Amplify(0.4))
            v = BlankClip(length=12, width=80, height=48, pixel_type="YV12", fps=24)
            return AudioDub(v, a.SetChannelMask({{AvsSyntax.Bool(mask != 0)}}, {{mask}}))
            """, audio: true);
        media.Info!.AudioChannels = 6;
        var project = new Project { Settings = new() { Width = 80, Height = 48, Fps = new(24, 1), AudioRate = 48000 }, Media = [media] };
        project.Timeline.Main.Add(new Segment { MediaId = media.Id, Out = 11 });

        foreach (var script in new[] { ScriptGenerator.GenerateMediaPreview(project, media), ScriptGenerator.Generate(project) })
        {
            Assert.Empty(script.Errors);
            using var env = new ScriptEnvironment();
            using var stereo = env.Eval(script.Text);
            using var input = env.Eval($"Import({AvsSyntax.Quote(media.Path)}, utf8=true).ResampleAudio(48000)");
            Assert.Equal(2, stereo.Info.NChannels);
            Assert.True(stereo.IsFloatAudio);
            Assert.Equal(input.Info.NumAudioSamples, stereo.Info.NumAudioSamples);
            var from = new byte[128 * input.BytesPerAudioFrame];
            var to = new byte[128 * stereo.BytesPerAudioFrame];
            input.GetAudio(100, 128, from);
            stereo.GetAudio(100, 128, to);
            for (int i = 0; i < 128; i++)
            {
                float Sample(int channel) => BitConverter.ToSingle(from, (6 * i + channel) * sizeof(float));
                double gc = Math.Sqrt(0.5);
                double Expected(int side) => mask == 0 ? Sample(side)
                    : (Sample(side) + gc * (Sample(2) + Sample(4 + side))) / (1 + 2 * gc);
                for (int side = 0; side < 2; side++)
                {
                    float actual = BitConverter.ToSingle(to, (2 * i + side) * sizeof(float));
                    Assert.InRange(Math.Abs(actual - Expected(side)), 0, 1e-6);
                }
            }
        }
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private MediaItem Source(string name, string script, bool audio = false) => new()
    {
        Id = "m1", Path = Write(name, script), Kind = MediaKind.Video,
        Info = new() { Container = "AviSynth", HasVideo = true, Width = 80, Height = 48, Fps = new(24, 1), DurationSeconds = 0.5,
            HasAudio = audio, AudioRate = audio ? 44100 : 0, AudioChannels = audio ? 1 : 0 },
    };

    private static bool IsColor(Clip clip, int frame, int channel)
    {
        int stride = clip.Info.Width * 4;
        byte[] bytes = new byte[stride * clip.Info.Height];
        clip.CopyFrameBgra(frame, bytes, stride);
        return bytes[20 * stride + 20 * 4 + channel] > 200;
    }

    private static bool HasSound(Clip clip, long start)
    {
        byte[] samples = new byte[128 * clip.BytesPerAudioFrame];
        clip.GetAudio(start, 128, samples);
        return samples.Any(b => b != 0);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
