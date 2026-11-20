using System.Collections.Concurrent;
using System.Diagnostics;
using AvsEditor.FrameServer;

namespace AvsEditor.App.Preview;

internal sealed class FrameBuffer(int generation, int frame, byte[] data)
{
    public int Generation { get; set; } = generation;
    public int Frame { get; set; } = frame;
    public byte[] Data { get; } = data;
}

/// <summary>
/// Drives preview of a script through the out-of-process frame server.
/// Scrubbing: the most recent request wins. Playback: frames are decoded ahead on a
/// worker thread and presented against the audio clock (or a stopwatch if silent).
/// The UI polls <see cref="TakeFrameToShow"/> from its render loop.
/// </summary>
internal sealed class PreviewEngine : IDisposable
{
    private const int PlaybackQueueDepth = 6;

    private FrameServerClient? _client;
    private readonly object _clientLock = new();
    private readonly Thread _worker;
    private readonly AutoResetEvent _wake = new(false);
    private volatile bool _disposed;

    private ScriptInfo? _info;
    private volatile int _generation;
    private readonly ConcurrentQueue<FrameBuffer> _ready = new();
    private readonly ConcurrentBag<FrameBuffer> _free = new();

    // Scrub state
    private volatile int _requestedFrame = -1;
    private int _lastFetched = -1;
    private int _lastFetchedGeneration = -1;

    // Playback state
    private volatile bool _playing;
    /// <summary>Playing, but the clock (and audio) wait for the first frame: after a far seek
    /// (e.g. restarting from the end) decoding it can take a while, and starting the clock
    /// early made video skip its first frames while the audio ran on.</summary>
    private bool _awaitingFirstFrame;
    private int _playStartFrame;
    private volatile int _playTargetFrame;
    private AudioOutput? _audio;
    private readonly Stopwatch _clock = new();
    private float _volume = 1f;

    private volatile string? _frameError;
    private volatile string? _fatalError;

    public PreviewEngine()
    {
        _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "Preview frame worker" };
        _worker.Start();
    }

    public ScriptInfo? Info => _info;
    public bool IsPlaying => _playing;
    public PreviewMatrix Matrix { get; set; } = PreviewMatrix.Auto;

    /// <summary>Error from the most recent frame fetch (cleared on success).</summary>
    public string? FrameError => _frameError;

    /// <summary>Host crash / audio failure, reported once.</summary>
    public string? TakeFatalError() => Interlocked.Exchange(ref _fatalError, null);

    public float Volume
    {
        get => _volume;
        set { _volume = value; if (_audio != null) _audio.Volume = value; }
    }

    // ---- Opening ---------------------------------------------------------

    /// <summary>
    /// Open a script on a background thread. If a previous open is still running (e.g. indexing
    /// a large file), the host is killed and restarted.
    /// </summary>
    public Task<ScriptInfo> OpenAsync(string path)
    {
        Stop();
        Interlocked.Increment(ref _generation);
        _info = null;
        _frameError = null;
        DrainReady();

        FrameServerClient? stale = null;
        lock (_clientLock)
        {
            if (_client != null && (_opening || !_client.IsAlive))
            {
                stale = _client;
                _client = null;
            }
        }
        stale?.Abort();
        stale?.Dispose();

        int gen = _generation;
        return Task.Run(() =>
        {
            var client = GetOrStartClient();
            _opening = true;
            try
            {
                var info = client.Open(path, Matrix);
                if (gen == _generation)
                {
                    _info = info;
                    _lastFetched = -1;
                    _wake.Set();
                }
                return info;
            }
            catch (HostCrashedException)
            {
                lock (_clientLock) if (_client == client) _client = null;
                client.Dispose();
                throw;
            }
            finally
            {
                _opening = false;
            }
        });
    }

    private volatile bool _opening;

    private FrameServerClient GetOrStartClient()
    {
        lock (_clientLock)
        {
            if (_client == null || !_client.IsAlive)
            {
                _client?.Dispose();
                _client = FrameServerClient.Start();
            }
            return _client;
        }
    }

    public void Close()
    {
        Stop();
        Interlocked.Increment(ref _generation);
        _info = null;
        DrainReady();
        lock (_clientLock)
        {
            if (_client?.IsAlive == true)
                try { _client.Close(); } catch { /* ignore */ }
        }
    }

    // ---- Scrubbing -------------------------------------------------------

    public void RequestFrame(int n)
    {
        _requestedFrame = n;
        _wake.Set();
    }

    // ---- Playback --------------------------------------------------------

    public void Play(int fromFrame)
    {
        var info = _info;
        if (info == null || !info.HasVideo || _playing) return;
        if (fromFrame >= info.FrameCount - 1) fromFrame = 0;

        _playStartFrame = fromFrame;
        _playTargetFrame = fromFrame;
        _frameError = null;
        _clock.Reset();
        _awaitingFirstFrame = true;
        // _playing before the new generation: otherwise the worker can serve the last scrub
        // request under the play generation, and that frame blocks the head of the play queue.
        _playing = true;
        Interlocked.Increment(ref _generation);
        DrainReady();

        if (info.HasAudio)
        {
            try
            {
                long startSample = (long)Math.Round(fromFrame * (double)info.AudioRate * info.FpsDenominator / info.FpsNumerator);
                var client = GetOrStartClient();
                _audio = new AudioOutput(client, info, startSample, _volume);
                _audio.Failed += ex => { _fatalError = "Audio playback failed: " + ex.Message; _playing = false; };
            }
            catch (Exception ex)
            {
                _audio?.Dispose();
                _audio = null;
                _fatalError = "Audio playback unavailable, playing silently: " + ex.Message;
            }
        }

        _wake.Set();
    }

    public void Stop()
    {
        if (!_playing && _audio == null) return;
        _playing = false;
        _audio?.Dispose();
        _audio = null;
        _clock.Stop();
        Interlocked.Increment(ref _generation);
        DrainReady();
        _wake.Set();
    }

    /// <summary>The frame that should be on screen now, according to the playback clock.</summary>
    private int ClockFrame(ScriptInfo info)
    {
        double seconds = _audio?.PlayedSeconds ?? _clock.Elapsed.TotalSeconds;
        return _playStartFrame + (int)Math.Floor(seconds * info.FpsNumerator / info.FpsDenominator);
    }

    // ---- Presentation (UI thread) ----------------------------------------

    /// <summary>
    /// Called from the UI render loop. Returns a frame to display (caller must hand it back
    /// via <see cref="Recycle"/>), or null if nothing new. Sets <paramref name="playbackEnded"/>
    /// when playback reaches the end.
    /// </summary>
    public FrameBuffer? TakeFrameToShow(out bool playbackEnded)
    {
        playbackEnded = false;
        var info = _info;
        if (info == null) return null;
        int gen = _generation;

        FrameBuffer? candidate = null;
        if (_playing)
        {
            if (_awaitingFirstFrame)
            {
                while (_ready.TryPeek(out var first) && first.Generation != gen) { _ready.TryDequeue(out _); Recycle(first); }
                if (_ready.IsEmpty) return null;
                _awaitingFirstFrame = false;
                _clock.Start();
                _audio?.Start();
            }
            int target = ClockFrame(info);
            _playTargetFrame = target;
            while (_ready.TryPeek(out var f))
            {
                if (f.Generation != gen) { _ready.TryDequeue(out _); Recycle(f); continue; }
                if (f.Frame > target) break;
                _ready.TryDequeue(out _);
                if (candidate != null) Recycle(candidate);
                candidate = f;
            }
            if (target >= info.FrameCount)
            {
                playbackEnded = true;
                _wake.Set();
            }
        }
        else
        {
            // Scrub: only the newest frame matters.
            while (_ready.TryDequeue(out var f))
            {
                if (candidate != null) Recycle(candidate);
                candidate = f.Generation == gen ? f : Discard(f);
            }
        }
        return candidate;
    }

    private FrameBuffer? Discard(FrameBuffer f) { Recycle(f); return null; }

    public void Recycle(FrameBuffer f)
    {
        var info = _info;
        if (info != null && f.Data.Length == info.FrameBytes) _free.Add(f);
    }

    private void DrainReady()
    {
        while (_ready.TryDequeue(out var f)) Recycle(f);
    }

    private FrameBuffer RentBuffer(ScriptInfo info, int gen, int frame)
    {
        while (_free.TryTake(out var b))
        {
            if (b.Data.Length == info.FrameBytes)
            {
                b.Generation = gen;
                b.Frame = frame;
                return b;
            }
        }
        return new FrameBuffer(gen, frame, new byte[info.FrameBytes]);
    }

    // ---- Worker ----------------------------------------------------------

    private void WorkerLoop()
    {
        int playNext = 0;
        int playGen = -1;
        while (!_disposed)
        {
            var info = _info;
            int gen = _generation;
            var client = _client;
            if (info == null || !info.HasVideo || client == null || _opening)
            {
                _wake.WaitOne(100);
                continue;
            }

            try
            {
                if (_playing)
                {
                    if (playGen != gen) { playGen = gen; playNext = _playStartFrame; }
                    if (playNext >= info.FrameCount || _ready.Count >= PlaybackQueueDepth)
                    {
                        _wake.WaitOne(5);
                        continue;
                    }
                    // Fallen behind? Skip straight to what's needed.
                    int target = _playTargetFrame;
                    if (playNext < target) playNext = target;
                    if (playNext >= info.FrameCount) continue;

                    var buf = RentBuffer(info, gen, playNext);
                    client.GetFrame(playNext, buf.Data);
                    if (gen == _generation) _ready.Enqueue(buf); else Recycle(buf);
                    _frameError = null;
                    playNext++;
                }
                else
                {
                    int want = _requestedFrame;
                    if (want < 0 || (want == _lastFetched && _lastFetchedGeneration == gen))
                    {
                        _wake.WaitOne(100);
                        continue;
                    }
                    want = Math.Clamp(want, 0, info.FrameCount - 1);
                    var buf = RentBuffer(info, gen, want);
                    client.GetFrame(want, buf.Data);
                    _lastFetched = want;
                    _lastFetchedGeneration = gen;
                    if (gen == _generation) _ready.Enqueue(buf); else Recycle(buf);
                    _frameError = null;
                }
            }
            catch (ScriptErrorException ex)
            {
                _frameError = ex.Message;
                _lastFetched = _requestedFrame;
                _lastFetchedGeneration = gen;
                if (_playing) { _playing = false; _fatalError = ex.Message; }
            }
            catch (HostCrashedException ex)
            {
                _fatalError = ex.Message;
                _playing = false;
                _info = null;
            }
            catch (ObjectDisposedException) { /* client replaced */ }
            catch (InvalidOperationException) { /* script closed mid-request */ }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        _wake.Set();
        _worker.Join(2000);
        lock (_clientLock)
        {
            _client?.Dispose();
            _client = null;
        }
    }
}
