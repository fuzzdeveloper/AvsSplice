// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using AvsSplice.Avs;
using AvsSplice.FrameServer;
using static AvsSplice.FrameServer.Protocol;

namespace AvsSplice.Host;

/// <summary>
/// Out-of-process AviSynth frame server. Launched by the app with "--pipe NAME".
/// All AviSynth calls happen on this one thread. If a plugin crashes, only this
/// process dies; the app notices the broken pipe and can restart it.
/// </summary>
internal static class Program
{
    private const int MaxAudioSamplesPerRequest = 1 << 16;

    private static int Main(string[] args)
    {
        var pipeName = ArgValue(args, "--pipe");
        if (pipeName == null)
        {
            Console.Error.WriteLine("usage: AvsSplice.Host --pipe NAME");
            return 2;
        }

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
        pipe.Connect(10_000);
        Profile.Role = "host";
        Profile.StartRun(truncate: false);
        using var server = new Server();
        try
        {
            server.Run(pipe);
        }
        catch (IOException)
        {
            // App went away.
        }
        return 0;
    }

    private static string? ArgValue(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private sealed class Server : IDisposable
    {
        private ScriptEnvironment? _env;
        private Clip? _clip;
        private ScriptInfo? _info;
        private MemoryMappedFile? _mmf;
        private MemoryMappedViewAccessor? _view;
        private int _openCounter;

        public void Run(Stream pipe)
        {
            while (true)
            {
                using var msg = ReadMessage(pipe);
                if (msg == null) return;
                var cmd = (Command)msg.ReadByte();
                if (cmd == Command.Shutdown) return;
                try
                {
                    Handle(cmd, msg, pipe);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"{cmd} failed: {ex}");
                    WriteMessage(pipe, w => { w.Write((byte)Status.Error); w.Write(ex.Message); });
                }
            }
        }

        private void Handle(Command cmd, BinaryReader msg, Stream pipe)
        {
            switch (cmd)
            {
                case Command.Hello:
                    WriteMessage(pipe, w => { w.Write((byte)Status.Ok); w.Write(Protocol.Version); });
                    break;

                case Command.Open:
                {
                    var path = msg.ReadString();
                    var workingDir = msg.ReadString();
                    var matrix = (PreviewMatrix)msg.ReadInt32();
                    var closeWatch = Profile.Start();
                    CloseScript();
                    Profile.Write("close (env + plugins)", ("total", Profile.Mark(closeWatch)));
                    var info = Open(path, matrix, workingDir);
                    WriteMessage(pipe, w => { w.Write((byte)Status.Ok); info.Write(w); });
                    break;
                }

                case Command.GetFrame:
                {
                    int n = msg.ReadInt32();
                    var (clip, info) = RequireOpen();
                    if (!info.HasVideo) throw new InvalidOperationException("Script has no video");
                    n = Math.Clamp(n, 0, Math.Max(0, info.FrameCount - 1));
                    unsafe
                    {
                        byte* p = null;
                        _view!.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
                        try
                        {
                            var dest = new Span<byte>(p + _view.PointerOffset + info.VideoOffset, info.FrameBytes);
                            clip.CopyFrameBgra(n, dest, info.FrameStride);
                        }
                        finally { _view.SafeMemoryMappedViewHandle.ReleasePointer(); }
                    }
                    WriteMessage(pipe, w => { w.Write((byte)Status.Ok); w.Write(n); });
                    break;
                }

                case Command.GetAudio:
                {
                    long start = msg.ReadInt64();
                    int count = msg.ReadInt32();
                    var (clip, info) = RequireOpen();
                    if (!info.HasAudio) throw new InvalidOperationException("Script has no audio");
                    count = Math.Clamp(count, 0, MaxAudioSamplesPerRequest);
                    unsafe
                    {
                        byte* p = null;
                        _view!.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
                        try
                        {
                            var dest = new Span<byte>(p + _view.PointerOffset + info.AudioOffset, count * clip.BytesPerAudioFrame);
                            clip.GetAudio(start, count, dest);
                        }
                        finally { _view.SafeMemoryMappedViewHandle.ReleasePointer(); }
                    }
                    WriteMessage(pipe, w => { w.Write((byte)Status.Ok); w.Write(count); });
                    break;
                }

                case Command.Close:
                    CloseScript();
                    WriteMessage(pipe, w => w.Write((byte)Status.Ok));
                    break;

                default:
                    throw new InvalidDataException($"Unknown command {cmd}");
            }
        }

        private (Clip, ScriptInfo) RequireOpen() =>
            _clip != null && _info != null ? (_clip, _info) : throw new InvalidOperationException("No script open");

        private ScriptInfo Open(string path, PreviewMatrix matrix, string workingDir)
        {
            var watch = Profile.Start();
            _env = new ScriptEnvironment();
            long afterEnv = Profile.Mark(watch);
            // Evaluate the generated script with the project folder as the base for relative
            // paths (opening/item code assets). Evaluating the text rather than importing the
            // temporary file avoids resolving them from the temp-script folder.
            Clip source;
            long afterPlugins = afterEnv;
            string pluginDetail = "";
            if (string.IsNullOrEmpty(workingDir))
                source = _env.ImportFile(path);
            else
            {
                string text = File.ReadAllText(path);
                if (Profile.Enabled && SplitPluginLoads(text) is { } split)
                {
                    // Profiling only: load the plugins as separate statements so their own cost
                    // can be told apart from opening the media (ffms2's index, L-SMASH's .lwi).
                    foreach (var (label, segment) in split.Loads)
                    {
                        var loadWatch = Profile.Start();
                        _env.EvalStatements(segment, workingDir);
                        pluginDetail += $" {label}={Profile.Mark(loadWatch)}ms";
                    }
                    afterPlugins = Profile.Mark(watch);
                    source = EvalProfiled(split.Remainder, workingDir);
                }
                else
                    source = Profile.Enabled ? EvalProfiled(text, workingDir) : _env.Eval(text, workingDir);
            }
            long afterEval = Profile.Mark(watch);
            var sourceFormat = DescribeFormat(source);
            _clip = PreviewPipeline.Build(_env, source, matrix);
            if (!ReferenceEquals(source, _clip)) source.Dispose();
            long afterBuild = Profile.Mark(watch);

            var vi = _clip.Info;
            long videoBytes = vi.HasVideo ? (long)vi.Width * 4 * vi.Height : 0;
            long audioBytes = vi.HasAudio ? (long)MaxAudioSamplesPerRequest * _clip.BytesPerAudioFrame : 0;
            long videoOffset = 0;
            long audioOffset = Align(videoBytes, 4096);
            long total = Math.Max(4096, audioOffset + audioBytes);

            var name = $"AvsSplice.Host.{Environment.ProcessId}.{++_openCounter}";
            _mmf = MemoryMappedFile.CreateNew(name, total, MemoryMappedFileAccess.ReadWrite);
            _view = _mmf.CreateViewAccessor(0, total, MemoryMappedFileAccess.ReadWrite);

            _info = new ScriptInfo(
                vi.Width, vi.Height, vi.FpsNumerator, vi.FpsDenominator,
                vi.HasVideo ? vi.NumFrames : 0, vi.HasVideo, vi.HasAudio,
                vi.AudioSamplesPerSecond, vi.NChannels, vi.NumAudioSamples,
                sourceFormat, name, videoOffset, audioOffset, MaxAudioSamplesPerRequest);
            long totalMs = Profile.Mark(watch);
            Profile.Write($"open frames={(vi.HasVideo ? vi.NumFrames : 0)} {vi.Width}x{vi.Height}{pluginDetail}",
                ("env+autoload", afterEnv), ("plugins", afterPlugins - afterEnv), ("body", afterEval - afterPlugins),
                ("build", afterBuild - afterEval), ("mmf", totalMs - afterBuild), ("total", totalMs));
            return _info;
        }

        /// <summary>
        /// Profiling helper: splits the top-level <c>LoadPlugin(...)</c> lines into their own
        /// segments (labelled with the DLL name) plus the rest of the script. Returns null when
        /// there is nothing to split, so the normal single-Eval path is used.
        /// </summary>
        private static (List<(string Label, string Code)> Loads, string Remainder)? SplitPluginLoads(string text)
        {
            var ends = new List<(string Label, int End)>();
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != 'L' || (i > 0 && text[i - 1] != '\n') || !text.AsSpan(i).StartsWith("LoadPlugin(")) continue;
                int end = text.IndexOf('\n', i);
                if (end < 0) return null; // last line: no remainder to evaluate
                ends.Add((PluginLabel(text[(i + 11)..end]), end + 1));
                i = end;
            }
            if (ends.Count == 0) return null;

            var loads = new List<(string, string)>(ends.Count);
            int start = 0;
            foreach (var (label, end) in ends)
            {
                loads.Add((label, text[start..end]));
                start = end;
            }
            return (loads, text[start..]);
        }

        /// <summary>The quoted first argument of a <c>LoadPlugin</c> line, as a file name.</summary>
        private static string PluginLabel(string line)
        {
            int a = line.IndexOf('"'), b = a < 0 ? -1 : line.IndexOf('"', a + 1);
            string name = b > a + 1 ? Path.GetFileName(line[(a + 1)..b]) : "";
            return name.Length > 0 ? name : "plugin";
        }

        /// <summary>
        /// Profiling helper: evaluates the script one blank-line-separated section at a time (outside
        /// function bodies) and logs the slowest sections, which is what tells media opens apart
        /// from the filter graph. Errors still propagate; falls back to a single Eval when the
        /// environment does not carry variables across Evals.
        /// </summary>
        private Clip EvalProfiled(string text, string workingDir)
        {
            if (!CarriesVariablesAcrossEvals(text) || SplitSections(text) is not { Count: > 1 } sections)
                return _env!.Eval(text, workingDir);

            var timings = new List<(string Section, long Ms)>(sections.Count);
            try
            {
                Clip? result = null;
                for (int i = 0; i < sections.Count; i++)
                {
                    var sectionWatch = Profile.Start();
                    if (i == sections.Count - 1) result = _env!.Eval(sections[i].Code, workingDir);
                    else _env!.EvalStatements(sections[i].Code, workingDir);
                    timings.Add((sections[i].Label, Profile.Mark(sectionWatch)));
                }
                string slowest = string.Join(" | ", timings.OrderByDescending(t => t.Ms).Take(6).Select(t => $"{t.Ms}ms {t.Section}"));
                Profile.Write($"sections ({timings.Count}): {slowest}");
                return result!;
            }
            catch (AvisynthException ex)
            {
                // Diagnostics must not break the preview: redo the whole script in one Eval.
                Profile.Write($"sections failed after {timings.Count}, retrying as one Eval: {ex.Message}");
                return _env!.Eval(text, workingDir);
            }
        }

        /// <summary>
        /// Probes whether the environment keeps script variables between two Eval calls, which is
        /// what section-by-section evaluation relies on (it is not documented, so it is verified).
        /// </summary>
        private bool CarriesVariablesAcrossEvals(string text)
        {
            if (!text.Contains(" = ")) return false; // nothing to carry over: not worth probing
            try
            {
                _env!.EvalStatements("avssplice_profile_probe = 1");
                _env.EvalStatements("avssplice_profile_probe = avssplice_profile_probe + 1");
                _env.EvalStatements("avssplice_profile_probe = 0");
                return true;
            }
            catch (AvisynthException)
            {
                Profile.Write("sections unavailable: Eval does not keep variables");
                return false;
            }
        }

        /// <summary>
        /// Splits a script at blank lines that are outside braces (function bodies), so each
        /// section is a complete set of statements. Comment-only sections are dropped.
        /// </summary>
        private static List<(string Label, string Code)> SplitSections(string text)
        {
            var lines = new List<(int Start, int End, string Text)>();
            for (int pos = 0; pos < text.Length;)
            {
                int newline = text.IndexOf('\n', pos);
                int end = newline < 0 ? text.Length : newline + 1;
                lines.Add((pos, end, text[pos..end].TrimEnd('\r', '\n')));
                pos = end;
            }

            var sections = new List<(string Label, string Code)>();
            int depth = 0, start = 0, k = 0;
            for (; k < lines.Count; k++)
            {
                string line = lines[k].Text;
                depth += line.Count(c => c == '{') - line.Count(c => c == '}');
                if (depth > 0 || line.Trim().Length > 0 || k == start) continue;
                if (lines[k - 1].Text.TrimEnd().EndsWith('\\')) continue; // line continuation
                AddSection(sections, text, lines, start, k);
                start = k + 1;
            }
            if (start < lines.Count) AddSection(sections, text, lines, start, lines.Count);
            // The generated script ends with "<timeline expression>" followed by "return last";
            // "last" is not carried between Evals, so those two must be evaluated together.
            if (sections.Count > 1)
            {
                sections[^2] = (sections[^2].Label, sections[^2].Code + sections[^1].Code);
                sections.RemoveAt(sections.Count - 1);
            }
            return sections;
        }

        private static void AddSection(List<(string Label, string Code)> sections, string text,
            List<(int Start, int End, string Text)> lines, int from, int to)
        {
            if (to <= from) return;
            string code = text[lines[from].Start..lines[to - 1].End];
            if (FirstCodeLine(code) is not { } label) return;
            sections.Add((label, code));
        }

        /// <summary>The first non-comment line of a section, trimmed short for the log.</summary>
        private static string? FirstCodeLine(string code)
        {
            foreach (string raw in code.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                return line.Length <= 90 ? line : line[..90] + "…";
            }
            return null;
        }

        private static long Align(long v, long a) => (v + a - 1) / a * a;

        private static string DescribeFormat(Clip c)
        {
            var vi = c.Info;
            var parts = new List<string>();
            if (vi.HasVideo)
                parts.Add($"{vi.Width}x{vi.Height} {(c.IsYuv ? "YUV" : c.IsRgb ? "RGB" : "?")} {c.BitsPerComponent}-bit (pixel_type 0x{vi.PixelType:X8})");
            else
                parts.Add("no video");
            parts.Add(vi.HasAudio ? $"{vi.AudioSamplesPerSecond} Hz {vi.NChannels}ch" : "no audio");
            return string.Join(", ", parts);
        }

        private void CloseScript()
        {
            _view?.Dispose(); _view = null;
            _mmf?.Dispose(); _mmf = null;
            _clip?.Dispose(); _clip = null;
            _env?.Dispose(); _env = null;
            _info = null;
        }

        public void Dispose() => CloseScript();
    }
}

/// <summary>Preview-only conversions: everything becomes 8-bit BGRA video and float audio.</summary>
internal static class PreviewPipeline
{
    public static Clip Build(ScriptEnvironment env, Clip source, PreviewMatrix matrix)
    {
        var steps = new List<Clip>();
        var current = source;
        try
        {
            if (current.Info.HasVideo && !current.IsBgr32)
            {
                if (current.BitsPerComponent != 8)
                    current = Track(env.Invoke("ConvertBits", current, (null, 8)));
                current = current.IsYuv
                    ? Track(env.Invoke("ConvertToRGB32", current, ("matrix", MatrixName(matrix, current.Info.Height))))
                    : Track(env.Invoke("ConvertToRGB32", current));
            }
            if (current.Info.HasAudio && !current.IsFloatAudio)
                current = Track(env.Invoke("ConvertAudioToFloat", current));
        }
        catch
        {
            foreach (var c in steps) c.Dispose();
            source.Dispose();
            throw;
        }

        // Intermediate clips are referenced by the final filter chain; release our handles.
        foreach (var c in steps) if (!ReferenceEquals(c, current)) c.Dispose();
        if (!ReferenceEquals(source, current)) source.Dispose();
        return current;

        Clip Track(Clip c) { steps.Add(c); return c; }
    }

    public static string MatrixName(PreviewMatrix m, int height) => m switch
    {
        PreviewMatrix.Rec601 => "Rec601",
        PreviewMatrix.Rec709 => "Rec709",
        PreviewMatrix.PcRec601 => "PC.601",
        PreviewMatrix.PcRec709 => "PC.709",
        _ => height >= 720 ? "Rec709" : "Rec601",
    };
}
