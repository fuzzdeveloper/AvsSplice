// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Avs.Native;
using AvsSplice.Core;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;
using Xunit.Abstractions;

namespace AvsSplice.Tests;

/// <summary>
/// "Grouping only re-organises the project": the same material built flat, partially grouped or
/// nested must render the same pictures and the same audio, and the comparator must be able to
/// say so (a project that differs by one edit has to be reported as different).
///
/// Compares the decoded frames byte for byte via <see cref="Clip.CopyFrameBgra"/> rather than an
/// AviSynth subtraction overlay, so a difference cannot hide behind clamping: the user's manual
/// pass (<c>docs/group-tests.md</c> → Equivalence pass) does the same with subtract overlays in
/// both directions and an audio editor.
///
/// Fixture-based cases use the user's own projects and exports in <c>vids/</c> (not committed)
/// and return early when they are missing; the built-in case needs only the standard test media.
/// </summary>
public class GroupEquivalenceTests(ITestOutputHelper output)
{
    private static string? FfprobePath => TestSourceTools.Ffprobe();
    private static string? Ffms2Path => TestSourceTools.Ffms2();
    private static string? LsmashPath => TestSourceTools.Lsmash();

    /// <summary>
    /// Frames compared per pair (the first and last always are). Decoding a 1080p frame costs
    /// ~2.5 ms and comparing it ~0.3 ms (a vectorised <c>SequenceEqual</c>), so sampling is what
    /// keeps the suite quick; low-resolution media would let every frame be compared instead.
    /// </summary>
    private const int FrameSamples = 150;

    private static string? RepoRoot
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "AvsSplice.slnx"))) return d.FullName;
            return null;
        }
    }

    /// <summary>The user's own projects/exports (gitignored) used by the fixture cases.</summary>
    private static string? VidsDir =>
        RepoRoot is { } root && Directory.Exists(Path.Combine(root, "vids"))
            ? Path.Combine(root, "vids") : null;

    /// <summary>Small committed clips (480x270, 30 fps, ~50 kB) for the built-in case.</summary>
    private static string? TestMediaDir =>
        RepoRoot is { } root && Directory.Exists(Path.Combine(root, "tests", "testmedia"))
            ? Path.Combine(root, "tests", "testmedia") : null;

    private bool ToolsAvailable => File.Exists(FfprobePath) && File.Exists(Ffms2Path);

    private string? Fixture(string file)
    {
        if (!ToolsAvailable || VidsDir is not { } v)
        {
            output.WriteLine("SKIPPED: vids/ or ffprobe/ffms2 not available");
            return null;
        }
        string path = Path.Combine(v, file);
        if (!File.Exists(path))
        {
            output.WriteLine($"SKIPPED: {file} is missing");
            return null;
        }
        return path;
    }

    // ---- fixture projects -------------------------------------------------------------

    /// <summary>
    /// <c>testproject-grouped</c> and <c>testproject-ungrouped</c> hold the same material at
    /// different grouping levels (both keep a title-screen group), so every frame and sample
    /// must match.
    /// </summary>
    [Fact]
    public void GroupedProject_MatchesTheUngroupedOne()
    {
        using var ungrouped = LoadProject("testproject-ungrouped.avsproj");
        using var grouped = LoadProject("testproject-grouped.avsproj");
        if (ungrouped == null || grouped == null) return;

        AssertGroupingDoesNotChangeTheOutput(ungrouped.Clip, grouped.Clip, "ungrouped", "grouped");
    }

    /// <summary>Same material with only part of it grouped: still identical.</summary>
    [Fact]
    public void PartiallyGroupedProject_MatchesTheUngroupedOne()
    {
        using var ungrouped = LoadProject("testproject-ungrouped.avsproj");
        using var partial = LoadProject("testproject-partialgrouped.avsproj");
        if (ungrouped == null || partial == null) return;

        AssertGroupingDoesNotChangeTheOutput(ungrouped.Clip, partial.Clip, "ungrouped", "partialgrouped");
    }

    /// <summary>
    /// The control: <c>testproject-badmatch</c> is one deliberate edit away, so the comparator
    /// must see a difference. Without this the other cases could pass on a broken comparison.
    /// </summary>
    [Fact]
    public void BadMatchProject_IsReportedAsDifferent()
    {
        using var ungrouped = LoadProject("testproject-ungrouped.avsproj");
        using var bad = LoadProject("testproject-badmatch.avsproj");
        if (ungrouped == null || bad == null) return;

        AssertSomethingDiffers(ungrouped.Clip, bad.Clip, "ungrouped", "badmatch");
    }

    private Evaluated? LoadProject(string file)
    {
        if (Fixture(file) is not { } path) return null;
        var project = ProjectFile.Load(path);
        foreach (var m in project.Media)
            if (!File.Exists(m.Path))
            {
                output.WriteLine($"SKIPPED: {file} refers to missing media {m.Path}");
                return null;
            }
        var g = ScriptGenerator.Generate(project,
            new GeneratorOptions { Ffms2Path = Ffms2Path, LsmashPath = LsmashPath, ProjectPath = path });
        if (g.Errors.Count > 0)
        {
            output.WriteLine($"{file} has generator errors: {string.Join(" | ", g.Errors)}");
            return null;
        }
        output.WriteLine($"{file}: {g.FrameCount} frames");
        output.WriteLine(g.Text);
        return Evaluate(g, file);
    }

    // ---- fixture exports --------------------------------------------------------------

    /// <summary>
    /// The exported files, which is what the user compared by hand: the same two projects
    /// encoded to mp4 must decode to identical frames. Re-export the pair if this fails.
    /// </summary>
    [Fact]
    public void GroupedExport_MatchesTheUngroupedOne()
    {
        using var ungrouped = LoadExport("testproject-ungrouped.mp4");
        using var grouped = LoadExport("testproject-grouped.mp4");
        if (ungrouped == null || grouped == null) return;

        // The exports are AAC: decode round-trips are not bit-exact, so allow -60 dBFS.
        AssertGroupingDoesNotChangeTheOutput(ungrouped.Clip, grouped.Clip, "ungrouped.mp4", "grouped.mp4",
            tolerance: 1e-3);
    }

    [Fact]
    public void BadMatchExport_IsReportedAsDifferent()
    {
        using var ungrouped = LoadExport("testproject-ungrouped.mp4");
        using var bad = LoadExport("testproject-badmatch.mp4");
        if (ungrouped == null || bad == null) return;

        AssertSomethingDiffers(ungrouped.Clip, bad.Clip, "ungrouped.mp4", "badmatch.mp4",
            tolerance: 1e-3, samples: 200);
    }

    /// <summary>An exported file opened straight through FFMS2, in a format the comparer can read.</summary>
    private Evaluated? LoadExport(string file)
    {
        if (Fixture(file) is not { } path) return null;
        string script = $"""
            LoadPlugin("{Ffms2Path}")
            AudioDub(FFVideoSource("{path}").ConvertToRGB32(), FFAudioSource("{path}").ConvertAudioToFloat())
            """;
        return Evaluate(script, Path.GetFileName(path));
    }

    // ---- built from tests/testmedia --------------------------------------------------

    /// <summary>
    /// The same timeline built four ways — flat, one group around the first two clips, that group
    /// nested inside another, and one group around everything — must render identically.
    /// Exercises what the fixtures only happen to hit: a dissolve inside a grouped run, a video
    /// overlay trimmed out of another clip, a box overlay, text with fades at its default anchor,
    /// two audio clips (one ducks the main-track audio via <c>MainVolume</c>, one in a second
    /// lane), and a FadeOut → FadeIn on a plain clip outside any group.
    /// Every frame is compared: at 480x270 and 423 frames that is cheaper than sampling.
    /// </summary>
    /// <remarks>
    /// A transition on a <em>group</em> clip is deliberately kept out of this comparison. Such a
    /// transition fades the group's whole composite — its text, overlays and audio, not just the
    /// main track — which is the main reason the user wanted groups (fade a title screen and its
    /// overlay in one step instead of hand-matching a fade in every lane). See
    /// <see cref="TransitionOnAGroupClip_FadesTheGroupsOwnText"/>, which asserts that instead.
    /// </remarks>
    [Fact]
    public async Task FlatGroupedNestedAndFullyGroupedBuilds_RenderIdentically()
    {
        if (!ToolsAvailable || TestMediaDir is not { } media)
        {
            output.WriteLine("SKIPPED: tests/testmedia or ffprobe/ffms2 not available");
            return;
        }
        using var flat = await BuildProject(media, group: false, nested: false, full: false);
        using var grouped = await BuildProject(media, group: true, nested: false, full: false);
        using var nested = await BuildProject(media, group: true, nested: true, full: false);
        using var full = await BuildProject(media, group: false, nested: false, full: true);

        AssertGroupingDoesNotChangeTheOutput(flat.Clip, grouped.Clip, "flat", "grouped", int.MaxValue);
        AssertGroupingDoesNotChangeTheOutput(flat.Clip, nested.Clip, "flat", "nested", int.MaxValue);
        AssertGroupingDoesNotChangeTheOutput(flat.Clip, full.Clip, "flat", "fully grouped", int.MaxValue);
        AssertGroupingDoesNotChangeTheOutput(grouped.Clip, nested.Clip, "grouped", "nested", int.MaxValue);
    }

    /// <summary>
    /// A transition on a group clip fades the group's <em>whole composite</em> — the text and
    /// overlays inside it, not just the main track underneath. That is the point of grouping for
    /// this user ("fade the title screen and its overlay in one step"), so it is asserted here
    /// rather than treated as a grouping difference to iron out of the equivalence test.
    /// </summary>
    [Fact]
    public async Task TransitionOnAGroupClip_FadesTheGroupsOwnText()
    {
        if (!ToolsAvailable || TestMediaDir is not { } media)
        {
            output.WriteLine("SKIPPED: tests/testmedia or ffprobe/ffms2 not available");
            return;
        }
        // Without its own fades the text is at full opacity at frame 279, which sits near the end
        // of the group's 15-frame fade-out (frames 268..282).
        using var sharp = await BuildProject(media, group: true, nested: false, full: false, textFades: false);
        using var faded = await BuildProject(media, group: true, nested: false, full: false,
            textFades: false, groupFadeOut: 15);

        // The fade wraps the group *call*, so it applies to what the function returns; it must not
        // be inside the function, where it would fade only the group's main track.
        Assert.Matches(@"(?m)^(last|avssplice_seg_\d+)\.FadeOut0\(15, color=\$000000\) \+\+ ", faded.Script.Text);
        int start = faded.Script.Text.IndexOf("function avssplice_group_group_1(", StringComparison.Ordinal);
        Assert.True(start >= 0, "the grouped build has no group function");
        int end = faded.Script.Text.IndexOf("# ---- main track ----", start, StringComparison.Ordinal);
        Assert.True(end > start, "cannot find the end of the group function");
        string body = faded.Script.Text[start..end];
        Assert.DoesNotContain("FadeOut0", body);

        // And it shows: the brightest pixel of the frame can only drop like that if the white
        // text inside the group was faded along with everything else.
        Assert.Equal(sharp.Clip.Info.NumFrames, faded.Clip.Info.NumFrames);
        double before = Brightest(sharp, 279), after = Brightest(faded, 279);
        output.WriteLine($"frame 279, brightest pixel: {before:0.0} without the group fade, {after:0.0} with it");
        Assert.True(after < before * 0.7,
            $"frame 279 brightest was {after:0.0} with the group fade and {before:0.0} without it " +
            "— the fade does not look like it reaches the group's text");
    }

    private static double Brightest(Evaluated e, int frame)
    {
        int w = e.Clip.Info.Width, h = e.Clip.Info.Height;
        var buf = new byte[w * h * 4];
        e.Clip.CopyFrameBgra(frame, buf, w * 4);
        double best = 0;
        for (int i = 0; i < buf.Length; i += 4)
            best = Math.Max(best, 0.299 * buf[i + 2] + 0.587 * buf[i + 1] + 0.114 * buf[i]);
        return best;
    }

    /// <summary>
    /// The other direction: a transition <em>into</em> a group clip fades the group's content in.
    /// The emission path is the same one line (<c>out.FadeOut0(…, colour) ++ in.FadeIn0(…,
    /// colour)</c>, where either side may be a group call), but a fade-in that swallowed the
    /// caption would be easy to miss, so it is asserted too.
    /// </summary>
    [Fact]
    public async Task TransitionIntoAGroupClip_FadesTheGroupsOwnText()
    {
        if (!ToolsAvailable || TestMediaDir is not { } media)
        {
            output.WriteLine("SKIPPED: tests/testmedia or ffprobe/ffms2 not available");
            return;
        }
        // A 90-frame intro, then a 185-frame clip in a group. The caption is global frames
        // 95..174, which rebases to group frames 5..84 — so the group's first 15 frames (global
        // 90..104), the fade-in window, cross the caption.
        using var sharp = await BuildIntoProject(media, fadeIn: false);
        using var faded = await BuildIntoProject(media, fadeIn: true);

        // The fade-in lands on the group clip, not on something inside the function.
        Assert.Matches(@"(?m)^avssplice_seg_2 = avssplice_group_group_1\(", faded.Script.Text);
        Assert.Matches(@"(?m)^(last|avssplice_seg_\d+)\.FadeOut0\(15, color=\$000000\) \+\+ avssplice_seg_2\.FadeIn0\(15, color=\$000000\)",
            faded.Script.Text);
        int start = faded.Script.Text.IndexOf("function avssplice_group_group_1(", StringComparison.Ordinal);
        Assert.True(start >= 0, "the grouped build has no group function");
        int end = faded.Script.Text.IndexOf("# ---- main track ----", start, StringComparison.Ordinal);
        Assert.True(end > start, "cannot find the end of the group function");
        Assert.DoesNotContain("FadeIn0", faded.Script.Text[start..end]);

        // The caption is at full opacity at global frame 95 (group frame 5, a third of the way
        // into the fade-in), so the brightest pixel only drops like that if the group's content
        // faded as a whole.
        Assert.Equal(sharp.Clip.Info.NumFrames, faded.Clip.Info.NumFrames);
        double before = Brightest(sharp, 95), after = Brightest(faded, 95);
        output.WriteLine($"frame 95, brightest pixel: {before:0.0} with a hard cut into the group, {after:0.0} fading into it");
        Assert.True(after < before * 0.5,
            $"frame 95 brightest was {after:0.0} fading into the group and {before:0.0} on a hard cut " +
            "— the fade-in does not look like it reaches the group's text");
    }

    /// <summary>An intro clip, then one clip in a group carrying a caption, with or without a fade into it.</summary>
    private async Task<Evaluated> BuildIntoProject(string media, bool fadeIn)
    {
        var p = new Project();
        p.Settings.Width = 480;
        p.Settings.Height = 270;
        p.Settings.Resizer = "BilinearResize";

        var prober = new MediaProber(FfprobePath!);
        async Task<MediaItem> Import(string file)
        {
            string path = Path.Combine(media, file);
            var info = await prober.ProbeAsync(path);
            var m = new MediaItem
            {
                Id = p.NewId("m"), Path = path, Info = info,
                Kind = MediaProber.GuessKind(path, info),
            };
            p.Media.Add(m);
            return m;
        }

        var intro = await Import("3seconds-no-audio.mp4");       // 90 frames
        var clip = await Import("6seconds-with-audio.mp4");      // 185 frames

        var tl = p.Timeline;
        tl.Main.Add(new Segment
        {
            Id = p.NewId("s"), MediaId = intro.Id, In = 0, Out = 89,
            TransitionOut = fadeIn
                ? new Transition { Kind = TransitionKind.FadeInFadeOut, Frames = 15, Color = 0x000000 }
                : null,
        });
        tl.Main.Add(new Segment { Id = p.NewId("s"), MediaId = clip.Id, In = 0, Out = 184 });
        tl.Texts.Add(new TextItem
        {
            Id = p.NewId("t"), Text = "Into", Start = 95, Length = 80, Lane = 0, Size = 32, Align = 5,
        });

        var plan = Edits.PlanGroup(p, tl, [1], [], [0], []);
        Assert.Null(plan.Error);
        Assert.Empty(plan.Warnings);
        Assert.NotNull(Edits.ApplyGroup(p, tl, plan));
        Assert.Equal(2, tl.Main.Count);

        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path, LsmashPath = LsmashPath });
        Assert.Empty(g.Errors);
        string name = fadeIn ? "fade-in" : "hard cut";
        output.WriteLine($"--- built (into, {name}): {g.FrameCount} frames, {p.Groups.Count} group(s)");
        output.WriteLine(g.Text);
        return Evaluate(g, $"into({name})");
    }

    private async Task<Evaluated> BuildProject(string media, bool group, bool nested, bool full,
        bool textFades = true, int groupFadeOut = 0)
    {
        var p = new Project();
        p.Settings.Width = 480;
        p.Settings.Height = 270;
        p.Settings.Resizer = "BilinearResize";

        var prober = new MediaProber(FfprobePath!);
        async Task<MediaItem> Import(string file)
        {
            string path = Path.Combine(media, file);
            var info = await prober.ProbeAsync(path);
            var m = new MediaItem
            {
                Id = p.NewId("m"), Path = path, Info = info,
                Kind = MediaProber.GuessKind(path, info),
            };
            p.Media.Add(m);
            return m;
        }

        var longClip = await Import("6seconds-with-audio.mp4");      // 185 frames
        var shortClip = await Import("4seconds-with-audio.mp4");     // 118 frames
        var silentClip = await Import("3seconds-no-audio.mp4");      // 90 frames
        var music = await Import("7seconds-audio-only.m4a");         // ~232 frames of audio

        var tl = p.Timeline;
        tl.Main.Add(new Segment
        {
            Id = p.NewId("s"), MediaId = longClip.Id, In = 0, Out = 184,
            TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 20 },
        });
        // No transition leaving this one: that boundary becomes the group clip's own, and a
        // transition there fades the group's composite (see the remarks above).
        tl.Main.Add(new Segment { Id = p.NewId("s"), MediaId = shortClip.Id, In = 0, Out = 117 });
        // A FadeOut → FadeIn on a plain clip, outside any group: main track only, under the
        // text, so grouping cannot change it.
        tl.Main.Add(new Segment
        {
            Id = p.NewId("s"), MediaId = silentClip.Id, In = 0, Out = 89,
            TransitionOut = new Transition { Kind = TransitionKind.FadeInFadeOut, Frames = 15, Color = 0xDFFC12 },
        });
        tl.Main.Add(new Segment { Id = p.NewId("s"), MediaId = shortClip.Id, In = 40, Out = 89 });
        // 185 + 118 - 20 + 90 + 50 = 423 frames (a FadeOut → FadeIn keeps its length).

        // A video overlay trimmed out of another clip's media.
        tl.Overlays.Add(new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Media, MediaId = silentClip.Id, In = 10,
            Start = 30, Length = 80, Lane = 0, X = 40, Y = 30, Width = 160, Height = 90,
        });
        tl.Overlays.Add(new OverlayItem
        {
            Id = p.NewId("o"), Kind = OverlayKind.Box, Start = 100, Length = 70, Lane = 1,
            X = 200, Y = 180, Width = 200, Height = 60, Opacity = 0.6,
        });
        tl.Texts.Add(new TextItem
        {
            Id = p.NewId("t"), Text = "Equivalence", Start = 200, Length = 80, Lane = 0,
            Size = 32, Align = 5, FadeIn = textFades ? 10 : 0, FadeOut = textFades ? 10 : 0,
        });
        // One clips ducks the main track while it plays, the other sits in a second lane.
        tl.Audio.Add(new AudioClip
        {
            Id = p.NewId("a"), MediaId = music.Id, Start = 40, In = 0, Out = 219, Lane = 0,
            MainVolume = 0.2, FadeIn = 15, FadeOut = 15,
        });
        tl.Audio.Add(new AudioClip
        {
            Id = p.NewId("a"), MediaId = music.Id, Start = 250, In = 120, Out = 149, Lane = 1, Volume = 0.5,
        });

        // "grouped" groups the first two clips. The run is 0..282, so every item above stays
        // inside it: grouping trims items that overhang, which would legitimately change output.
        if (group)
        {
            var plan = Edits.PlanGroup(p, tl, [0, 1], [0, 1], [0], [0, 1]);
            Assert.Null(plan.Error);
            Assert.Empty(plan.Warnings);
            var clip = Edits.ApplyGroup(p, tl, plan);
            Assert.NotNull(clip);
            if (groupFadeOut > 0)
                clip.TransitionOut = new Transition
                { Kind = TransitionKind.FadeInFadeOut, Frames = groupFadeOut, Color = 0x000000 };

            if (nested)
            {
                var content = p.FindGroup(clip.GroupId!)!.Content;
                var inner = Edits.PlanGroup(p, content, [0, 1], [0, 1], [0], [0, 1]);
                Assert.Null(inner.Error);
                Assert.Empty(inner.Warnings);
                Assert.NotNull(Edits.ApplyGroup(p, content, inner));
                Assert.Equal(3, tl.Main.Count);
                Assert.Single(content.Main);
            }
        }
        else if (full)
        {
            var plan = Edits.PlanGroup(p, tl, [0, 1, 2, 3], [0, 1], [0], [0, 1]);
            Assert.Null(plan.Error);
            Assert.Empty(plan.Warnings);
            Assert.NotNull(Edits.ApplyGroup(p, tl, plan));
            Assert.Single(tl.Main);
        }

        var g = ScriptGenerator.Generate(p, new GeneratorOptions { Ffms2Path = Ffms2Path, LsmashPath = LsmashPath });
        Assert.Empty(g.Errors);
        var name = full ? "fully grouped" : nested ? "nested" : group ? "grouped" : "flat";
        output.WriteLine($"--- built ({name}): {g.FrameCount} frames, {p.Groups.Count} group(s)");
        output.WriteLine(g.Text);
        return Evaluate(g, $"built({name})");
    }

    // ---- evaluation and comparison -----------------------------------------------------

    /// <summary>A script's evaluated clip plus the environment that owns it.</summary>
    private sealed class Evaluated(string label, ScriptEnvironment env, Clip clip, GeneratedScript script) : IDisposable
    {
        public string Label { get; } = label;
        public Clip Clip { get; } = clip;
        public GeneratedScript Script { get; } = script;

        public void Dispose()
        {
            Clip.Dispose();
            env.Dispose();
        }
    }

    private Evaluated Evaluate(GeneratedScript script, string label)
    {
        Assert.Empty(script.Errors);
        // The project format is YUV; the comparer reads BGRA, so convert at the very end (after
        // "return last", which the generator always emits last). Identical pictures stay
        // identical through the deterministic conversion.
        string text = script.Text;
        int at = text.LastIndexOf("return last", StringComparison.Ordinal);
        Assert.True(at >= 0, "generated script has no final 'return last'");
        text = text[..at] + "return last.ConvertToRGB32()" + text[(at + "return last".Length)..];

        var env = new ScriptEnvironment();
        try
        {
            return new Evaluated(label, env, env.Eval(text), script);
        }
        catch
        {
            env.Dispose();
            throw;
        }
    }

    private Evaluated? Evaluate(string text, string label)
    {
        var env = new ScriptEnvironment();
        try
        {
            var clip = env.Eval(text);
            return new Evaluated(label, env, clip, new GeneratedScript { Text = text });
        }
        catch
        {
            env.Dispose();
            throw;
        }
    }

    private void Describe(string a, string b, Comparison c, bool control)
    {
        output.WriteLine($"{a} vs {b}{(control ? " (control)" : "")}: " +
                         $"{c.ComparedFrames} of {c.Frames} frames compared, {c.DifferingFrames} differ; " +
                         $"{c.AudioWindows} audio chunks, {c.DifferingAudioWindows} differ; " +
                         (c.DifferingFrameIndices.Count > 0
                             ? $"frames {string.Join(",", c.DifferingFrameIndices.Take(24))}" +
                               (c.DifferingFrameIndices.Count > 24 ? "…" : "") + "; " : "") +
                         (c.WorstAudioDelta > 0 ? $" (worst sample delta {c.WorstAudioDelta:0.######})" : ""));
    }

    /// <summary>Frames that differ, and the worst audio difference, between two decoded clips.</summary>
    private sealed record Comparison(int Frames, int ComparedFrames, int DifferingFrames, int AudioWindows,
        int DifferingAudioWindows, double WorstAudioDelta, string? FirstFrame, string? FirstAudio,
        IReadOnlyList<int> DifferingFrameIndices)
    {
        public bool Identical => DifferingFrames == 0 && DifferingAudioWindows == 0;
    }

    /// <summary>
    /// Compares the pictures and the audio of two decoded clips. Frames are compared as raw
    /// BGRA (<see cref="Span{T}.SequenceEqual{T}"/> is vectorised: the byte loop this used to do
    /// cost 15 ms per 1080p frame, three times the cost of decoding it) and audio in one-second
    /// chunks over the whole timeline, with a tolerance far below anything audible.
    /// <paramref name="samples"/> caps how many frames are looked at; pass a huge value to
    /// compare every frame.
    /// </summary>
    private Comparison Compare(Clip a, Clip b, int samples = FrameSamples, double tolerance = 1e-6)
    {
        Assert.Equal(a.Info.Width, b.Info.Width);
        Assert.Equal(a.Info.Height, b.Info.Height);
        Assert.Equal(a.Info.NumFrames, b.Info.NumFrames);      // same length, to the frame
        Assert.Equal(a.Info.AudioSamplesPerSecond, b.Info.AudioSamplesPerSecond);
        Assert.Equal(a.Info.NChannels, b.Info.NChannels);
        Assert.Equal(a.Info.NumAudioSamples, b.Info.NumAudioSamples);

        int frames = a.Info.NumFrames;
        int stride = Math.Max(1, frames / Math.Max(1, samples));
        var indices = new List<int> { 0, frames - 1 };
        for (int f = stride; f < frames - 1; f += stride) indices.Add(f);

        int w = a.Info.Width, h = a.Info.Height, bytes = w * h * 4;
        var bufA = new byte[bytes];
        var bufB = new byte[bytes];
        int compared = 0;
        string? firstFrame = null;
        var differing = new List<int>();
        foreach (int f in indices.Distinct().OrderBy(i => i))
        {
            a.CopyFrameBgra(f, bufA, w * 4);
            b.CopyFrameBgra(f, bufB, w * 4);
            compared++;
            var pa = bufA.AsSpan();
            var pb = bufB.AsSpan();
            if (pa.SequenceEqual(pb)) continue;
            // Rare path: say how different it is, and where, for the failure message.
            int diff = 0, maxDelta = 0, minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = (y * w + x) * 4;
                    bool any = false;
                    for (int c = 0; c < 4; c++)
                    {
                        int d = Math.Abs(pa[i + c] - pb[i + c]);
                        if (d == 0) continue;
                        any = true;
                        diff++;
                        maxDelta = Math.Max(maxDelta, d);
                    }
                    if (!any) continue;
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                }
            differing.Add(f);
            firstFrame ??= $"frame {f}: {diff} of {bytes} bytes differ (max {maxDelta}) " +
                           $"inside x {minX}..{maxX}, y {minY}..{maxY}";
        }

        // Audio: the whole track in one-second chunks. Project scripts are compared with a
        // float-noise tolerance; decoded AAC exports get a lossy-codec one (-60 dBFS), far below
        // the differences the control produces.
        long total = a.Info.NumAudioSamples;
        int bytesPerFrame = a.Info.NChannels * AvsConstants.BytesPerSample(a.Info.SampleType);
        int window = Math.Min(48000, (int)Math.Max(1, total));
        var audioA = new byte[window * bytesPerFrame];
        var audioB = new byte[window * bytesPerFrame];
        int windows = 0, differingWindows = 0;
        double worst = 0;
        string? firstAudio = null;
        for (long start = 0; start < total; start += window)
        {
            int count = (int)Math.Min(window, total - start);
            if (count <= 0) break;
            a.GetAudio(start, count, audioA.AsSpan(0, count * bytesPerFrame));
            b.GetAudio(start, count, audioB.AsSpan(0, count * bytesPerFrame));
            windows++;
            var pa = audioA.AsSpan(0, count * bytesPerFrame);
            var pb = audioB.AsSpan(0, count * bytesPerFrame);
            if (pa.SequenceEqual(pb)) continue;
            double max = 0;
            for (int i = 0; i < count * a.Info.NChannels; i++)
                max = Math.Max(max, Math.Abs(
                    BitConverter.ToSingle(pa.Slice(i * 4)) - BitConverter.ToSingle(pb.Slice(i * 4))));
            worst = Math.Max(worst, max);
            if (max <= tolerance) continue;
            differingWindows++;
            firstAudio ??= $"from sample {start}: max sample difference {max:0.######}";
        }

        return new Comparison(frames, compared, differing.Count, windows, differingWindows,
            worst, firstFrame, firstAudio, differing);
    }

    private void AssertGroupingDoesNotChangeTheOutput(Clip expected, Clip actual, string a, string b,
        int samples = 150, double tolerance = 1e-6)
    {
        var c = Compare(expected, actual, samples, tolerance);
        Describe(a, b, c, control: false);
        Assert.True(c.Identical,
            $"{a} and {b} must render identically but {c.FirstFrame ?? "-"}; {c.FirstAudio ?? "-"}");
    }

    /// <summary>
    /// The control has to see a difference in a project that differs by one edit somewhere
    /// unknown, so it looks at three times as many frames as the equality checks.
    /// </summary>
    private void AssertSomethingDiffers(Clip a, Clip b, string la, string lb, double tolerance = 1e-6,
        int samples = 400)
    {
        // A stride of 2-3 frames cannot hide a difference that lasts two frames or more, so the
        // control does not pass by sampling luck. (Decoded mp4 frames cost ~3x a cached mkv one,
        // so the export control samples fewer.)
        var c = Compare(a, b, samples: samples, tolerance: tolerance);
        Describe(la, lb, c, control: true);
        Assert.False(c.Identical,
            $"{la} and {lb} are supposed to differ, but every sampled frame and audio window matched " +
            "— the comparison is not detecting differences");
    }
}

