// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Collections.Concurrent;
using System.Diagnostics;
using AvsSplice.FrameServer;

namespace AvsSplice.App.Preview;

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
    /// <summary>The frame currently on screen, kept out of the free pool (UI thread). Pressing
    /// play while paused re-uses it instead of decoding the same frame again, and a seek to the
    /// frame that is already displayed does not re-render it.</summary>
    private FrameBuffer? _shown;

    // Playback state
    private volatile bool _playing;
    /// <summary>Playing, but the clock (and audio) wait for the first frame: after a far seek
    /// (e.g. restarting from the end) decoding it can take a while, and starting the clock
    /// early made video skip its first frames while the audio ran on.</summary>
    private bool _awaitingFirstFrame;
    private int _playStartFrame;
    private volatile int _playTargetFrame;
    private readonly Stopwatch _clock = new();
    private float _volume = 1f;
    private volatile float _rate = 1f;

    // Audio device: created (initialising WASAPI costs ~250–350 ms) on a background thread
    // when a script is opened, then kept across pauses, seeks and edits. Re-creating it per
    // Play() (as before) made every unpause wait for the device initialisation.
    private readonly object _audioLock = new();
    private AudioOutput? _audio;
    /// <summary>Identifies the open script the audio device belongs to. Unlike
    /// <see cref="_generation"/> this is not bumped by play/stop/seek, so a device that is
    /// still being prepared is not thrown away when the user presses play.</summary>
    private volatile int _audioGen;
    private volatile bool _audioPending;
    private long _audioPendingSince;
    private string? _audioError;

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
        set { _volume = value; lock (_audioLock) _audio?.Volume = value; }
    }

    public const float MinPlaybackRate = 0.125f;
    public const float MaxPlaybackRate = 8f;

    /// <summary>
    /// Preview speed multiplier. Audio only plays at 1× (there is no tempo shifting, so other
    /// rates would play pitch-shifted or drift out of sync); they drive the clock silently.
    /// Changing it during playback is the caller's business: restart playback at the current
    /// frame so the new rate is anchored there.
    /// </summary>
    public float PlaybackRate
    {
        get => _rate;
        set => _rate = Math.Clamp(value, MinPlaybackRate, MaxPlaybackRate);
    }

    // ---- Opening ---------------------------------------------------------

    /// <summary>
    /// Open a script on a background thread. If a previous open is still running (e.g. indexing
    /// a large file), the host is killed and restarted.
    /// </summary>
    public Task<ScriptInfo> OpenAsync(string path, string? workingDir = null)
    {
        Stop();
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _audioGen);
        _frameError = null;
        DrainReady();
        DropShown(); // the on-screen frame belongs to the previous script
        _info = null;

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
                var info = client.Open(path, Matrix, workingDir);
                if (gen == _generation)
                {
                    _info = info;
                    _lastFetched = -1;
                    AttachAudio(client, info);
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
        Interlocked.Increment(ref _audioGen);
        _info = null;
        DrainReady();
        DropShown();
        _audioPending = false;
        DropAudio();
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
        // Scrub position that is already on screen (e.g. pausing, or dragging within one frame):
        // don't decode it a second time, it would only hold up the next request.
        if (!_playing && _shown is { } shown && shown.Frame == n && shown.Generation == _generation)
        {
            _lastFetched = n;
            _lastFetchedGeneration = _generation;
            return;
        }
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
        int prevGen = _generation;
        Interlocked.Increment(ref _generation);
        DrainReady();
        // The frame on screen is the one playback starts from (pause -> play, or play after a
        // scrub): re-tag it as the first frame of this play instead of decoding it again.
        if (_shown is { } shown && shown.Frame == fromFrame && shown.Generation == prevGen)
        {
            shown.Generation = _generation;
            _shown = null;
            _ready.Enqueue(shown);
        }

        // The audio device is prepared when the script is opened; report a setup failure
        // once, when the user actually tries to play.
        if (info.HasAudio)
        {
            var err = _audioError;
            _audioError = null;
            if (err != null) _fatalError = err;
        }

        _wake.Set();
    }

    public void Stop()
    {
        bool wasPlaying = _playing;
        _playing = false;
        // Keep the device: pause instead of tearing it down (a new WASAPI client costs
        // ~250–350 ms, which used to make every unpause feel like a half-second hang).
        lock (_audioLock)
            try { _audio?.Pause(); } catch { /* device gone */ }
        if (!wasPlaying) return;
        _clock.Stop();
        // Drop the last scrub target: after a pause the only frame that matters is the one
        // the panel asks for, and re-serving the old one both wastes a decode and can make
        // the preview jump back before that request arrives.
        _requestedFrame = -1;
        Interlocked.Increment(ref _generation);
        DrainReady();
        // The pixels on screen are still the frame they claim to be; only the queue is stale.
        if (_shown != null) _shown.Generation = _generation;
        _wake.Set();
    }

    // ---- Audio device ----------------------------------------------------

    /// <summary>Called on the open task: reuse the device if the format matches, else prepare a new one.</summary>
    private void AttachAudio(FrameServerClient client, ScriptInfo info)
    {
        _audioPending = false;
        _audioError = null;
        // A script without audio keeps any already-initialised device (paused): switching
        // back to a script with the same format then does not pay the device setup again.
        if (!info.HasAudio) return;
        lock (_audioLock)
        {
            if (_audio != null && _audio.Matches(info))
            {
                _audio.Rebind(client, info);
                return;
            }
        }
        DropAudio();
        StartPrepareAudio(client, info, _audioGen);
    }

    private void StartPrepareAudio(FrameServerClient client, ScriptInfo info, int audioGen)
    {
        _audioError = null;
        _audioPendingSince = Environment.TickCount64;
        _audioPending = true;
        float volume = _volume;
        Task.Run(() =>
        {
            AudioOutput? prepared = null;
            try
            {
                prepared = new AudioOutput(client, info, volume);
                prepared.Prepare();
                prepared.Failed += ex => { _fatalError = "Audio playback failed: " + ex.Message; _playing = false; };
            }
            catch (Exception ex)
            {
                try { prepared?.Pause(); prepared?.Dispose(); } catch { /* ignore */ }
                if (audioGen == _audioGen)
                {
                    _audioError = "Audio playback unavailable, playing silently: " + ex.Message;
                    _audioPending = false;
                }
                return;
            }

            if (audioGen != _audioGen) // a newer script was opened meanwhile
            {
                try { prepared.Dispose(); } catch { /* ignore */ }
                return;
            }
            AudioOutput? previous;
            lock (_audioLock)
            {
                previous = _audio;
                _audio = prepared;
            }
            if (previous != null)
                try { previous.Pause(); previous.Dispose(); } catch { /* ignore */ }
            _audioPending = false;
        });
    }

    /// <summary>Stops and releases the audio device (not from the feeder thread).</summary>
    private void DropAudio()
    {
        AudioOutput? audio;
        lock (_audioLock)
        {
            audio = _audio;
            _audio = null;
        }
        if (audio == null) return;
        try { audio.Pause(); audio.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>Starts the device for this play at the frame playback began from.</summary>
    private void StartAudio()
    {
        var info = _info;
        AudioOutput? audio;
        lock (_audioLock) audio = _audio;
        if (info == null || audio == null || !info.HasAudio) return;
        if (Math.Abs(_rate - 1f) > 0.0001f) return; // silent at other speeds, see PlaybackRate
        long startSample = (long)Math.Round(_playStartFrame * (double)info.AudioRate * info.FpsDenominator / info.FpsNumerator);
        try
        {
            audio.Volume = _volume;
            audio.Start(startSample);
        }
        catch (Exception ex)
        {
            _fatalError = "Audio playback failed: " + ex.Message;
            DropAudio();
        }
    }

    /// <summary>The frame that should be on screen now, according to the playback clock.</summary>
    private int ClockFrame(ScriptInfo info)
    {
        double seconds = _clock.Elapsed.TotalSeconds;
        lock (_audioLock)
        {
            var audio = _audio;
            if (audio is { IsRunning: true }) seconds = audio.PlayedSeconds;
        }
        return _playStartFrame + (int)Math.Floor(seconds * _rate * info.FpsNumerator / info.FpsDenominator);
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
                // Wait for the audio device while it is being initialised (only right after an
                // open); don't hang the first frame forever if the device never comes up.
                if (_audioPending && Environment.TickCount64 - _audioPendingSince < 2000) return null;
                _awaitingFirstFrame = false;
                _clock.Start();
                StartAudio();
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

    /// <summary>Hands back a frame the UI has shown; the latest one is kept for an instant
    /// resume (see <see cref="Play"/>), older ones go back to the pool.</summary>
    public void Presented(FrameBuffer f)
    {
        var old = _shown;
        _shown = f;
        if (old != null) Recycle(old);
    }

    private void DropShown()
    {
        var shown = _shown;
        _shown = null;
        if (shown != null) Recycle(shown);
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
                    // Already queued (the frame the paused preview was showing, re-tagged by
                    // Play): no need to decode it again.
                    if (_ready.TryPeek(out var head) && head.Generation == gen && head.Frame == playNext)
                    {
                        playNext++;
                        continue;
                    }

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
                DropAudio(); // it is bound to the dead host
            }
            catch (ObjectDisposedException) { /* client replaced */ }
            catch (InvalidOperationException) { /* script closed mid-request */ }
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _audioGen); // invalidate a pending audio prepare
        _audioPending = false;
        DropShown();
        DropAudio();
        _wake.Set();
        _worker.Join(2000);
        lock (_clientLock)
        {
            _client?.Dispose();
            _client = null;
        }
    }
}
