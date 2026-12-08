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
                    CloseScript();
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
            _env = new ScriptEnvironment();
            // Evaluate the generated script with the project folder as the base for relative
            // paths (opening/item code assets). Evaluating the text rather than importing the
            // temporary file avoids resolving them from the temp-script folder.
            var source = string.IsNullOrEmpty(workingDir)
                ? _env.ImportFile(path)
                : _env.Eval(File.ReadAllText(path), workingDir);
            var sourceFormat = DescribeFormat(source);
            _clip = PreviewPipeline.Build(_env, source, matrix);
            if (!ReferenceEquals(source, _clip)) source.Dispose();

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
            return _info;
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
