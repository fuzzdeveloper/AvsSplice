// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text.Json;
using AvsSplice.Core;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// Crash-recovery files: what they hold, where they go, and when they are removed. Pure file
/// work — no window, no media needs to exist.
/// </summary>
public class AutosaveTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "avas-autosave-" + Guid.NewGuid().ToString("N"));
    private readonly string _folder;
    private readonly string _src;

    public AutosaveTests()
    {
        _folder = Path.Combine(_root, "autosave");
        _src = Path.Combine(_root, "project");
        Directory.CreateDirectory(_src);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
        catch { /* the test process may still hold a file on slow machines */ }
    }

    private string ProjectPath(string name = "demo") => Path.Combine(_src, name + ".avsproj");
    private string MediaPath(string name = "a.mp4") => Path.Combine(_src, "clips", name);

    /// <summary>A project with one of everything that matters to a round trip.</summary>
    private Project Sample()
    {
        var media = new MediaItem
        {
            Id = "m1", Path = MediaPath(), Kind = MediaKind.Video,
            Info = new MediaInfo
            {
                Container = "mp4", HasVideo = true, Width = 1280, Height = 720,
                Fps = new Rational(25, 1), DurationSeconds = 10, HasAudio = true, AudioRate = 48000, AudioChannels = 2,
            },
            FrameCount = 250, FrameCountFps = new Rational(25, 1),
        };
        var logo = new MediaItem { Id = "m2", Path = MediaPath("logo.png"), Kind = MediaKind.Image };
        var group = new Group { Id = "g1" };
        group.Content.Main.Add(new Segment { Id = "gs1", MediaId = "m1", In = 0, Out = 24 });

        var p = new Project
        {
            Settings = new ProjectSettings { Width = 1280, Height = 720, Fps = new Rational(25, 1), PixelType = PixelType.YV12 },
            CustomCodeStart = "# opening code",
        };
        p.Media.Add(media);
        p.Media.Add(logo);
        p.Timeline.Main.Add(new Segment
        {
            Id = "s1", MediaId = "m1", In = 10, Out = 109, Label = "intro", Volume = 0.5, Speed = 2, Loops = 2,
            CustomCode = "return last.Blur(0.5)", TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 12 },
        });
        p.Timeline.Main.Add(new Segment { Id = "s2", GroupId = "g1", In = 0, Out = 9, Label = "scene" });
        p.Timeline.Texts.Add(new TextItem
        {
            Id = "t1", Text = "hello", Start = 5, Length = 40, Lane = 1, Font = "Tahoma", Size = 48, X = 100, Y = 20,
            FadeIn = 5, CustomCode = "return last",
        });
        p.Timeline.Texts[0].Keyframes.Add(new OverlayKeyframe { Frame = 0, X = 100, Y = 20 });
        p.Timeline.Texts[0].Keyframes.Add(new OverlayKeyframe { Frame = 39, X = 500, Y = 300 });
        p.Timeline.Overlays.Add(new OverlayItem
        {
            Id = "o1", Kind = OverlayKind.Media, MediaId = "m2", In = 0, Start = 12, Length = 30, Lane = 0,
            X = 30, Y = 40, Opacity = 0.5, Mode = OverlayMode.Add, Label = "logo",
        });
        p.Timeline.Audio.Add(new AudioClip { Id = "a1", MediaId = "m1", Start = 0, In = 0, Out = 49, Volume = 0.8, FadeIn = 5 });
        p.Groups.Add(group);
        return p;
    }

    [Fact]
    public void WriteThenLoad_RoundTripsTheProjectAndItsOrigin()
    {
        var project = Sample();
        var saved = new DateTime(2026, 2, 9, 12, 34, 56, 789, DateTimeKind.Utc);

        string file = Autosave.Write(_folder, project, ProjectPath(), saved);

        Assert.True(File.Exists(file));
        Assert.Equal(".avsautosave", Path.GetExtension(file));
        var pending = Assert.Single(Autosave.LoadAll(_folder));
        Assert.Equal(file, pending.FilePath);
        Assert.Equal(ProjectPath(), pending.OriginalPath);
        Assert.Equal("demo", pending.Title);
        Assert.Equal(saved, pending.SavedUtc);
        Assert.Equal(ProjectFile.Serialize(project), ProjectFile.Serialize(pending.Project));
        Assert.Equal("# opening code", pending.Project.CustomCodeStart);
        Assert.Single(pending.Project.Groups);
        Assert.Single(pending.Project.Timeline.Audio);
        Assert.Equal(2, pending.Project.Timeline.Texts[0].Keyframes.Count);
    }

    [Fact]
    public void Write_StoresMediaPathsAbsolutely()
    {
        // A normal save would relativize paths against the project folder; the recovery file must
        // not, so it reads back correctly from the autosave folder (or anywhere else).
        var project = Sample();
        string file = Autosave.Write(_folder, project, ProjectPath(), DateTime.UtcNow);

        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var paths = doc.RootElement.GetProperty("project").GetProperty("media").EnumerateArray()
            .Select(m => m.GetProperty("path").GetString()!).ToList();

        Assert.All(paths, p => Assert.True(Path.IsPathRooted(p), p));
        Assert.Contains(MediaPath(), paths);
        Assert.Equal(MediaPath(), Autosave.Read(file)!.Project.Media[0].Path);
    }

    [Fact]
    public void Write_IsAtomicAndLeavesNoTempFiles()
    {
        for (int i = 0; i < 3; i++)
        {
            var project = Sample();
            project.CustomCodeStart = "write " + i;
            Autosave.Write(_folder, project, ProjectPath(), DateTime.UtcNow);
        }

        Assert.Empty(Directory.EnumerateFiles(_folder, "*.tmp"));
        var pending = Assert.Single(Autosave.LoadAll(_folder));
        Assert.Equal("write 2", pending.Project.CustomCodeStart);
    }

    [Fact]
    public void SameProject_WritesOneFile_AndOtherProjectsGetTheirOwn()
    {
        Autosave.Write(_folder, Sample(), ProjectPath(), DateTime.UtcNow.AddMinutes(-5));
        Autosave.Write(_folder, Sample(), ProjectPath(), DateTime.UtcNow);
        Assert.Single(Autosave.LoadAll(_folder));

        // Case and folder separators do not make a new copy of the same project.
        Autosave.Write(_folder, Sample(), Path.Combine(_src + Path.DirectorySeparatorChar, "demo.avsproj"), DateTime.UtcNow);
        Assert.Single(Autosave.LoadAll(_folder));

        Autosave.Write(_folder, Sample(), ProjectPath("other"), DateTime.UtcNow);
        Assert.Equal(2, Autosave.LoadAll(_folder).Count);
    }

    [Fact]
    public void UntitledProject_GetsItsOwnFileAndTitle()
    {
        string file = Autosave.Write(_folder, Sample(), null, DateTime.UtcNow);
        var pending = Assert.Single(Autosave.LoadAll(_folder));

        Assert.StartsWith("untitled-", Path.GetFileName(file));
        Assert.Equal("Untitled", pending.Title);
        Assert.Null(pending.OriginalPath);
        Assert.False(File.ReadAllText(file).Contains("originalPath", StringComparison.Ordinal));
    }

    [Fact]
    public void LoadAll_ReturnsNewestFirst_AndSkipsCorruptFiles()
    {
        var now = DateTime.UtcNow;
        Autosave.Write(_folder, Sample(), ProjectPath("old"), now.AddHours(-2));
        Autosave.Write(_folder, Sample(), ProjectPath("new"), now);
        File.WriteAllText(Path.Combine(_folder, "broken.avsautosave"), "{ not json");

        var pending = Autosave.LoadAll(_folder);

        Assert.Equal(["new", "old"], pending.Select(p => p.Title));
    }

    [Fact]
    public void MissingFolder_IsEmptyAndPruneDoesNothing()
    {
        string missing = Path.Combine(_root, "never-created");
        Assert.Empty(Autosave.LoadAll(missing));
        Autosave.Prune(missing);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public void Discard_RemovesOnlyThatFile()
    {
        string first = Autosave.Write(_folder, Sample(), ProjectPath("one"), DateTime.UtcNow);
        Autosave.Write(_folder, Sample(), ProjectPath("two"), DateTime.UtcNow);

        Autosave.Discard(first);

        Assert.Equal("two", Assert.Single(Autosave.LoadAll(_folder)).Title);
    }

    [Fact]
    public void DiscardFor_RemovesTheProjectCopy_AndLeavesOthers()
    {
        Autosave.Write(_folder, Sample(), ProjectPath("one"), DateTime.UtcNow);
        Autosave.Write(_folder, Sample(), null, DateTime.UtcNow);

        Autosave.DiscardFor(_folder, ProjectPath("one"));

        Assert.Equal("Untitled", Assert.Single(Autosave.LoadAll(_folder)).Title);
    }

    [Fact]
    public void Prune_DropsOldCopiesAndKeepsTheNewest()
    {
        var now = DateTime.UtcNow;
        Autosave.Write(_folder, Sample(), ProjectPath("stale"), now.AddDays(-30));
        Autosave.Write(_folder, Sample(), ProjectPath("a"), now.AddMinutes(-3));
        Autosave.Write(_folder, Sample(), ProjectPath("b"), now.AddMinutes(-2));
        Autosave.Write(_folder, Sample(), ProjectPath("c"), now.AddMinutes(-1));

        Autosave.Prune(_folder, maxAge: TimeSpan.FromDays(1), maxFiles: 2);

        Assert.Equal(["c", "b"], Autosave.LoadAll(_folder).Select(p => p.Title));
    }

    [Fact]
    public void Prune_ClearsTempFilesACrashLeftBehind()
    {
        string file = Autosave.Write(_folder, Sample(), ProjectPath(), DateTime.UtcNow);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, "half-written");
        File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow - TimeSpan.FromDays(1));

        Autosave.Prune(_folder);

        Assert.False(File.Exists(tmp));
        Assert.Single(Autosave.LoadAll(_folder));
    }
}
