// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using AvsSplice.Core;
using AvsSplice.Core.Media;
using AvsSplice.Core.Model;

namespace AvsSplice.Tests;

public class SplitBySceneTests
{
    [Fact]
    public void BuildFfmpegArgs_UsesSceneThresholdAndProgressOutput()
    {
        var args = SceneDetection.BuildFfmpegArgs(@"C:\clips\a.mp4", false, 0.3);
        string graph = Assert.Single(args, a => a.Contains("split=2"));
        Assert.Contains("select='gt(scene,0.3)',metadata=print,nullsink", graph);
        Assert.Contains("-progress", args);
        Assert.Single(args, a => a is "-map");
        Assert.DoesNotContain("-f", args.TakeWhile(a => a != "-i")); // no avisynth input format for ordinary media
    }

    [Fact]
    public void BuildFfmpegArgs_ForcesAviSynthInputForScripts()
    {
        var args = SceneDetection.BuildFfmpegArgs("clip.avs", true, 0.125);
        int i = args.ToList().IndexOf("-f");
        Assert.Equal("avisynth", args[i + 1]);
        Assert.Contains("select='gt(scene,0.125)',metadata=print", args.Single(a => a.Contains("split=2")));
    }

    [Theory]
    [InlineData(5.32, 25, 133)]
    [InlineData(5.32, 30, 160)]
    [InlineData(0.0, 30, 0)]
    [InlineData(11.72, 25, 293)]
    public void FrameForTime_IsFirstOutputFrameAtOrAfterTimestamp(double seconds, long fps, int expected) =>
        Assert.Equal(expected, SceneDetection.FrameForTime(seconds, new Rational(fps, 1)));

    [Fact]
    public void ParseMetadataTime_ReadsOnlySelectedFrameLines()
    {
        Assert.Equal(5.32, SceneDetection.ParseMetadataTime(
            "[Parsed_metadata_1 @ 000001] frame:0    pts:5320    pts_time:5.32"));
        Assert.Null(SceneDetection.ParseMetadataTime("[Parsed_metadata_1 @ 000001] lavfi.scene_score=0.528413"));
        Assert.Null(SceneDetection.ParseMetadataTime("  Duration: 00:09:02.50, start: 0.000000"));
    }

    [Fact]
    public void SplitSegmentAtSourceFrames_SplitsOnlySelectedSegmentAtMappedFrames()
    {
        var p = new Project();
        p.Media.Add(new MediaItem { Id = "m1", Path = @"C:\a.mp4", Kind = MediaKind.Video });
        var before = new Segment { Id = "before", MediaId = "m1", In = 0, Out = 4 };
        var target = new Segment
        {
            Id = "target", MediaId = "m1", In = 10, Out = 19,
            TransitionOut = new Transition { Kind = TransitionKind.Dissolve, Frames = 4 },
        };
        var after = new Segment { Id = "after", MediaId = "m1", In = 0, Out = 9 };
        p.Timeline.Main.AddRange([before, target, after]);

        // 0 and 25 are outside the segment; 10 is at In (no cut before it) and 19 (at Out) is valid.
        int cuts = Edits.SplitSegmentAtSourceFrames(p, p.Timeline, 1, [0, 10, 12, 15, 19, 25, 12]);

        Assert.Equal(3, cuts);
        Assert.Equal(6, p.Timeline.Main.Count);
        Assert.Same(before, p.Timeline.Main[0]);
        Assert.Same(after, p.Timeline.Main[5]);
        Assert.Equal([(10, 11), (12, 14), (15, 18), (19, 19)],
            p.Timeline.Main.Skip(1).Take(4).Select(s => (s.In, s.Out)));
        Assert.NotEqual(p.Timeline.Main[1].Id, p.Timeline.Main[2].Id);
        Assert.Null(p.Timeline.Main[1].TransitionOut);
        Assert.Equal(TransitionKind.Dissolve, p.Timeline.Main[4].TransitionOut!.Kind);
        Assert.Equal(5 + 10 + 10 - 4, p.Timeline.LayoutMain().Length); // dissolve overlap preserved
    }

    [Fact]
    public void TrimmedScanRange_CoversOneFrameBeforeInThroughOut()
    {
        var fps = new Rational(10, 1);
        var (start, duration) = SceneDetection.TrimmedScanRange(fps, 10, 19);
        Assert.Equal(0.9, start, 6);
        Assert.Equal(1.1, duration, 6);
        var (zeroStart, zeroDuration) = SceneDetection.TrimmedScanRange(fps, 0, 0);
        Assert.Equal(0, zeroStart);
        Assert.Equal(0.1, zeroDuration, 6);
    }

    [Fact]
    public void BuildFfmpegArgs_SeeksToTrimmedRangeBeforeInput()
    {
        var args = SceneDetection.BuildFfmpegArgs("clip.mp4", false, 0.3, 1.5, 2.0).ToList();
        int input = args.IndexOf("-i");
        int ss = args.IndexOf("-ss"), t = args.IndexOf("-t");
        Assert.True(ss >= 0 && ss < input);
        Assert.True(t >= 0 && t < input);
        Assert.Equal("1.5", args[ss + 1]);
        Assert.Equal("2", args[t + 1]);
    }

    [Fact]
    public async Task DetectsScenesAndLimitsScanToTrimmedRangeWhenFfmpegAvailable()
    {
        string? ffmpeg = TestSourceTools.Ffmpeg();
        if (string.IsNullOrEmpty(ffmpeg)) return;
        string dir = Path.Combine(Path.GetTempPath(), "avsed-scene-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string video = Path.Combine(dir, "scenes.avi");
            var psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            foreach (string a in new[]
            {
                "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", "64x64", "-r", "10", "-i", "-",
                "-c:v", "mjpeg", "-q:v", "2", video,
            }) psi.ArgumentList.Add(a);
            using (var make = Process.Start(psi)!)
            {
                byte[] frame = new byte[64 * 64 * 3];
                for (int f = 0; f < 60; f++)
                {
                    byte r = f < 20 ? (byte)255 : (byte)0;
                    byte g = f >= 40 ? (byte)255 : (byte)0;
                    byte b = f >= 20 && f < 40 ? (byte)255 : (byte)0;
                    for (int i = 0; i < frame.Length; i += 3)
                    {
                        frame[i] = r; frame[i + 1] = g; frame[i + 2] = b;
                    }
                    make.StandardInput.BaseStream.Write(frame);
                }
                make.StandardInput.Close();
                await make.WaitForExitAsync();
                if (make.ExitCode != 0) return;
            }

            var recorder = new ProgressRecorder();
            var result = await SceneDetection.DetectAsync(ffmpeg, video, false, 0.3, 0, 6.0, recorder);
            Assert.Null(result.Error);
            Assert.True(result.Timestamps.Count >= 2, $"Expected at least 2 scene cuts, got {result.Timestamps.Count}");
            Assert.Contains(result.Timestamps, t => Math.Abs(t - 2.0) < 0.2);
            Assert.Contains(result.Timestamps, t => Math.Abs(t - 4.0) < 0.2);
            Assert.Contains(recorder.Values, p => p > 0);

            // Trimmed to 1.5..2.5 s: only the 2 s cut is scanned and reported at absolute source time.
            var trimRecorder = new ProgressRecorder();
            var trimmed = await SceneDetection.DetectAsync(ffmpeg, video, false, 0.3, 1.5, 1.0, trimRecorder);
            Assert.Null(trimmed.Error);
            double cut = Assert.Single(trimmed.Timestamps);
            Assert.InRange(cut, 1.8, 2.2);
            Assert.Contains(trimRecorder.Values, p => p > 0);

            // Middle of one scene: no cuts, still a successful scan.
            var quiet = await SceneDetection.DetectAsync(ffmpeg, video, false, 0.3, 2.5, 1.0);
            Assert.Null(quiet.Error);
            Assert.Empty(quiet.Timestamps);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    private sealed class ProgressRecorder : IProgress<double>
    {
        private readonly List<double> _values = [];
        public IReadOnlyList<double> Values { get { lock (_values) return _values.ToArray(); } }
        public void Report(double value) { lock (_values) _values.Add(value); }
    }

    [Fact]
    public void SplitSegmentAtSourceFrames_RefusesGroupsLoopsAndBlanks()
    {
        var p = new Project();
        p.Media.Add(new MediaItem { Id = "m1", Path = @"C:\a.mp4", Kind = MediaKind.Video });
        p.Timeline.Main.Add(new Segment { Id = "g", MediaId = "m1", GroupId = "grp", In = 0, Out = 99 });
        p.Timeline.Main.Add(new Segment { Id = "loop", MediaId = "m1", In = 0, Out = 99, Loops = 2 });
        p.Timeline.Main.Add(new Segment { Id = "blank", BlankColor = 0, In = 0, Out = 99 });
        Assert.Equal(0, Edits.SplitSegmentAtSourceFrames(p, p.Timeline, 0, [10]));
        Assert.Equal(0, Edits.SplitSegmentAtSourceFrames(p, p.Timeline, 1, [10]));
        Assert.Equal(0, Edits.SplitSegmentAtSourceFrames(p, p.Timeline, 2, [10]));
        Assert.Equal(3, p.Timeline.Main.Count);
    }

    [Fact]
    public void SplitSegmentAtSourceFrames_MapsCutsAtSpeed()
    {
        var p = new Project();
        p.Media.Add(new MediaItem { Id = "m1", Path = @"C:\a.mp4", Kind = MediaKind.Video });
        var s = new Segment { Id = "s", MediaId = "m1", In = 0, Out = 99, Speed = 2 };
        p.Timeline.Main.Add(s);

        // Source frame 40 is shown at timeline frame 20.
        Assert.Equal(1, Edits.SplitSegmentAtSourceFrames(p, p.Timeline, 0, [40]));
        Assert.Equal(2, p.Timeline.Main.Count);
        Assert.Equal((0, 39), (p.Timeline.Main[0].In, p.Timeline.Main[0].Out));
        Assert.Equal((40, 99), (p.Timeline.Main[1].In, p.Timeline.Main[1].Out));
        Assert.All(p.Timeline.Main, x => Assert.Equal(2, x.Speed));
    }
}
