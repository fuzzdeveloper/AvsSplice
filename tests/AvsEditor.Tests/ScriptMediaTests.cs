using AvsEditor.Avs;
using AvsEditor.Core;
using AvsEditor.Core.Generation;
using AvsEditor.Core.Model;

namespace AvsEditor.Tests;

public sealed class ScriptMediaTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("AvsEditorScriptMedia").FullName;

    [Fact]
    public void ScriptClips_CanBeTrimmedAndJoined_WithNativeAudioAndSilence()
    {
        Write("picture.avsi", "BlankClip(length=12, width=80, height=48, pixel_type=\"YV12\", fps=24, audio_rate=44100, channels=1, color=$FF0000)");
        var first = Source("café.AVS", "Import(\"picture.avsi\")\nAudioDub(last, Tone(length=0.5, channels=1, samplerate=44100))", true);
        var second = Source("silent.avs", "avs_src_m1 = 123\nBlankClip(length=12, width=80, height=48, pixel_type=\"RGB32\", fps=24, audio_rate=0, color=$0000FF)");
        second.Id = "m2";
        var project = new Project { Settings = new() { Width = 96, Height = 64, PixelType = PixelType.RGB32 }, Media = [first, second] };
        project.Timeline.Main.Add(new Segment { MediaId = first.Id, In = 2, Out = 9, Crop = new() { Left = 1, Top = 1 } });
        project.Timeline.Main.Add(new Segment { MediaId = second.Id, In = 1, Out = 4 });

        string projectPath = Path.Combine(_dir, "outer.avsproj");
        ProjectFile.Save(project, projectPath);
        project = ProjectFile.Load(projectPath);
        var g = ScriptGenerator.Generate(project, new() { Ffms2Path = "should-not-be-loaded.dll" });
        Assert.Empty(g.Errors);
        Assert.DoesNotContain("LoadPlugin", g.Text);
        Assert.DoesNotContain("FFVideoSource", g.Text);
        Assert.DoesNotContain("FFAudioSource", g.Text);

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
        Assert.Single(g.Text.Split('\n'), line => line.StartsWith("avs_src_m1 = AvsEditorImportSource("));

        using var env = new ScriptEnvironment();
        using var clip = env.Eval(g.Text);
        Assert.Equal(15, clip.Info.NumFrames);
        Assert.True(IsColor(clip, 14, 1)); // Green
        Assert.True(HasSound(clip, 0));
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
