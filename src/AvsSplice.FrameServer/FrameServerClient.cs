// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.IO.Pipes;
using static AvsSplice.FrameServer.Protocol;

namespace AvsSplice.FrameServer;

/// <summary>An error reported by AviSynth (script/plugin/frame error). The host is still usable.</summary>
public sealed class ScriptErrorException(string message) : Exception(message);

/// <summary>The host process died or the pipe broke. Create a new client to continue.</summary>
public sealed class HostCrashedException(string message) : Exception(message);

/// <summary>
/// Talks to an out-of-process AvsSplice.Host. Thread-safe: requests are serialised,
/// so video and audio threads can share one client.
/// </summary>
public sealed class FrameServerClient : IDisposable
{
    private readonly Process _process;
    private readonly NamedPipeServerStream _pipe;
    private readonly object _lock = new();
    private readonly Queue<string> _stderr = new();
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _view;
    private bool _dead;

    public ScriptInfo? Info { get; private set; }

    private FrameServerClient(Process process, NamedPipeServerStream pipe)
    {
        _process = process;
        _pipe = pipe;
    }

    /// <summary>Default host location: next to the calling application.</summary>
    public static string DefaultHostPath => Path.Combine(AppContext.BaseDirectory, "AvsSplice.Host.exe");

    public static FrameServerClient Start(string? hostPath = null, TimeSpan? connectTimeout = null)
    {
        hostPath ??= DefaultHostPath;
        if (!File.Exists(hostPath)) throw new FileNotFoundException("Frame-server host not found", hostPath);

        var pipeName = $"AvsSplice.{Environment.ProcessId}.{Guid.NewGuid():N}";
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var psi = new ProcessStartInfo(hostPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("--pipe");
        psi.ArgumentList.Add(pipeName);
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start host");

        var client = new FrameServerClient(process, pipe);
        process.ErrorDataReceived += (_, e) => client.OnStderr(e.Data);
        process.OutputDataReceived += (_, e) => client.OnStderr(e.Data);
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        try
        {
            using var cts = new CancellationTokenSource(connectTimeout ?? TimeSpan.FromSeconds(15));
            var profile = Profile.Start();
            pipe.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
            var r = client.Request(w => w.Write((byte)Command.Hello));
            int version = r.ReadInt32();
            if (version != Protocol.Version)
                throw new InvalidOperationException($"Host protocol {version} != app protocol {Protocol.Version}");
            Profile.Write("host started", ("total", Profile.Mark(profile)));
        }
        catch
        {
            client.Dispose();
            throw;
        }
        return client;
    }

    public bool IsAlive => !_dead && !_process.HasExited;

    /// <summary>Recent host diagnostic output (for crash reports).</summary>
    public string RecentHostOutput { get { lock (_stderr) return string.Join(Environment.NewLine, _stderr); } }

    private void OnStderr(string? line)
    {
        if (line == null) return;
        lock (_stderr)
        {
            _stderr.Enqueue(line);
            while (_stderr.Count > 200) _stderr.Dequeue();
        }
    }

    /// <summary>Open (import) a script. Throws <see cref="ScriptErrorException"/> on script errors.</summary>
    /// <summary>
    /// Opens a script. <paramref name="workingDir"/> is the base for relative paths in the
    /// script (the project folder); it defaults to the script's own folder.
    /// </summary>
    public ScriptInfo Open(string scriptPath, PreviewMatrix matrix = PreviewMatrix.Auto, string? workingDir = null)
    {
        lock (_lock)
        {
            ReleaseView();
            Info = null;
            var r = Request(w =>
            {
                w.Write((byte)Command.Open);
                w.Write(Path.GetFullPath(scriptPath));
                w.Write(workingDir ?? "");
                w.Write((int)matrix);
            });
            var info = ScriptInfo.Read(r);
            _mmf = MemoryMappedFile.OpenExisting(info.SharedMemoryName, MemoryMappedFileRights.ReadWrite);
            _view = _mmf.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            Info = info;
            return info;
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            ReleaseView();
            Info = null;
            if (IsAlive) Request(w => w.Write((byte)Command.Close));
        }
    }

    /// <summary>Fetch frame <paramref name="n"/> as top-down BGRA (stride = width*4). Returns the frame actually delivered (clamped).</summary>
    public int GetFrame(int n, Span<byte> dest)
    {
        lock (_lock)
        {
            var info = Info ?? throw new InvalidOperationException("No script open");
            if (dest.Length < info.FrameBytes) throw new ArgumentException("Destination too small", nameof(dest));
            var r = Request(w => { w.Write((byte)Command.GetFrame); w.Write(n); });
            int delivered = r.ReadInt32();
            CopyFromView(info.VideoOffset, dest[..info.FrameBytes]);
            return delivered;
        }
    }

    /// <summary>Fetch interleaved float samples. <paramref name="count"/> is per channel and is clamped to the host's limit.</summary>
    public int GetAudio(long start, int count, Span<float> dest)
    {
        lock (_lock)
        {
            var info = Info ?? throw new InvalidOperationException("No script open");
            count = Math.Min(count, info.MaxAudioSamplesPerRequest);
            if (dest.Length < count * info.AudioChannels) throw new ArgumentException("Destination too small", nameof(dest));
            var r = Request(w => { w.Write((byte)Command.GetAudio); w.Write(start); w.Write(count); });
            int got = r.ReadInt32();
            var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(dest[..(got * info.AudioChannels)]);
            CopyFromView(info.AudioOffset, bytes);
            return got;
        }
    }

    private unsafe void CopyFromView(long offset, Span<byte> dest)
    {
        var view = _view ?? throw new InvalidOperationException("No shared memory");
        byte* p = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref p);
        try
        {
            new ReadOnlySpan<byte>(p + view.PointerOffset + offset, dest.Length).CopyTo(dest);
        }
        finally { view.SafeMemoryMappedViewHandle.ReleasePointer(); }
    }

    private BinaryReader Request(Action<BinaryWriter> body)
    {
        if (_dead) throw new HostCrashedException("Preview host is not running");
        BinaryReader? r;
        try
        {
            WriteMessage(_pipe, body);
            r = ReadMessage(_pipe);
        }
        catch (IOException ex)
        {
            throw Crashed(ex.Message);
        }
        if (r == null) throw Crashed("connection closed");

        var status = (Status)r.ReadByte();
        if (status == Status.Error) throw new ScriptErrorException(r.ReadString());
        return r;
    }

    private HostCrashedException Crashed(string detail)
    {
        _dead = true;
        string exit = "";
        try
        {
            if (_process.WaitForExit(2000))
                exit = $" (exit code 0x{_process.ExitCode:X8})";
        }
        catch { /* ignore */ }
        return new HostCrashedException($"The AviSynth preview host stopped unexpectedly{exit}: {detail}. " +
                                        "This usually means a plugin or script crashed.");
    }

    private void ReleaseView()
    {
        _view?.Dispose(); _view = null;
        _mmf?.Dispose(); _mmf = null;
    }

    /// <summary>Kill the host immediately (e.g. to abandon a long-running request). Pending calls throw.</summary>
    public void Abort()
    {
        _dead = true;
        try { if (!_process.HasExited) _process.Kill(true); } catch { /* ignore */ }
    }

    public void Dispose()
    {
        // A request may be blocked for a long time (e.g. FFMS2 indexing): don't wait for it.
        if (!Monitor.TryEnter(_lock, 250))
        {
            Abort();
            Monitor.Enter(_lock);
        }
        try
        {
            ReleaseView();
            if (!_dead && !_process.HasExited)
            {
                try { WriteMessage(_pipe, w => w.Write((byte)Command.Shutdown)); } catch { /* ignore */ }
                if (!_process.WaitForExit(1500))
                    try { _process.Kill(true); } catch { /* ignore */ }
            }
            _dead = true;
            _pipe.Dispose();
            _process.Dispose();
        }
        finally { Monitor.Exit(_lock); }
    }
}
