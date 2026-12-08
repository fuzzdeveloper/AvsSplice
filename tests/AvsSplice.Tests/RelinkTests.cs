// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

/// <summary>
/// <see cref="Edits.RelinkMedia"/>: finding a moved file or swapping a clip for a newer encode
/// only changes the media item. Everything references media by id, so clips, overlays, masks,
/// audio clips and audio replacements must keep working, while the details probed from the old
/// file must not survive.
/// </summary>
public class RelinkTests
{
    private static Project ProjectWithMedia(out MediaItem media)
    {
        var p = new Project();
        media = new MediaItem
        {
            Id = "m1",
            Path = @"C:\old\clip.mp4",
            Kind = MediaKind.Video,
            Info = new MediaInfo { HasVideo = true, Width = 1280, Height = 720, DurationSeconds = 2, Fps = Rational.Fps30 },
            FileSize = 1234,
            FileWriteTimeUtc = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            FrameCount = 60,
            FrameCountFps = Rational.Fps30,
        };
        p.Media.Add(media);
        return p;
    }

    [Fact]
    public void RelinkMedia_SwapsThePathAndDropsDetailsOfTheOldFile()
    {
        var p = ProjectWithMedia(out var m);

        Edits.RelinkMedia(p, m, @"D:\new\other.mp4");

        Assert.Equal(@"D:\new\other.mp4", m.Path);
        Assert.Null(m.Info);
        Assert.Null(m.FileSize);
        Assert.Null(m.FileWriteTimeUtc);
        Assert.False(m.HasFileStamp);
        Assert.Null(m.FrameCount);
        Assert.Null(m.FrameCountFps);
        // The item keeps its identity, so nothing else in the project has to be rewritten.
        Assert.Equal("m1", m.Id);
        Assert.Equal(MediaKind.Video, m.Kind);
        Assert.Equal("other.mp4", m.FileName);
    }

    [Fact]
    public void RelinkMedia_KeepsEveryReferenceByMediaId()
    {
        var p = ProjectWithMedia(out var m);
        var replacement = new MediaItem { Id = "m2", Path = @"C:\old\clean.wav", Kind = MediaKind.Video };
        replacement.AudioReplacementId = m.Id;
        p.Media.Add(replacement);
        var seg = Edits.AddSegment(p, m, 10, 39);
        var audio = Edits.AddAudio(p, m, 5);
        var overlay = Edits.AddOverlay(p, m, 5);
        var mask = new MediaItem { Id = "m3", Path = @"C:\old\mask.png", Kind = MediaKind.Image };
        p.Media.Add(mask);
        overlay.Mask = OverlayMask.MaskClip;
        overlay.MaskMediaId = mask.Id;

        Edits.RelinkMedia(p, m, @"D:\new\other.mp4");

        Assert.Same(m, p.FindMedia(seg.MediaId));
        Assert.Same(m, p.FindMedia(audio.MediaId));
        Assert.Same(m, p.FindMedia(overlay.MediaId));
        Assert.Equal(10, seg.In);
        Assert.Equal(39, seg.Out);
        Assert.Equal(m.Id, replacement.AudioReplacementId);
    }

    [Fact]
    public void RelinkMedia_GeneratedScriptUsesTheNewFile()
    {
        var p = ProjectWithMedia(out var m);
        int segOut = m.FrameCount!.Value - 1;
        Edits.AddSegment(p, m, 0, segOut);

        Edits.RelinkMedia(p, m, @"D:\new\other.mp4");
        m.Info = new MediaInfo { HasVideo = true, Width = 1280, Height = 720, DurationSeconds = 2, Fps = Rational.Fps30 };

        string script = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = @"C:\plugins\ffms2.dll" }).Text;
        Assert.Contains("other.mp4", script);
        Assert.DoesNotContain("clip.mp4", script);
    }

    [Fact]
    public void RelinkMedia_RejectsAnEmptyPathOrAForeignItem()
    {
        var p = ProjectWithMedia(out var m);
        Assert.Throws<ArgumentException>(() => Edits.RelinkMedia(p, m, "  "));
        var foreign = new MediaItem { Id = "x", Path = @"C:\x.mp4", Kind = MediaKind.Video };
        Assert.Throws<ArgumentException>(() => Edits.RelinkMedia(p, foreign, @"C:\y.mp4"));
        Assert.Equal(@"C:\old\clip.mp4", m.Path);
    }

    [Fact]
    public void RelinkMedia_IsStoredRelativeToTheProjectFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "avsed-relink-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var p = ProjectWithMedia(out var m);
            Edits.RelinkMedia(p, m, Path.Combine(dir, "sub", "other.mp4"));

            string json = ProjectFile.Serialize(p, Path.Combine(dir, "proj.avsproj"));
            Assert.Contains(Path.Combine("sub", "other.mp4").Replace(@"\", @"\\"), json);

            var loaded = ProjectFile.Deserialize(json, Path.Combine(dir, "proj.avsproj"));
            Assert.Equal(Path.Combine(dir, "sub", "other.mp4"), loaded.Media[0].Path);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }
}
