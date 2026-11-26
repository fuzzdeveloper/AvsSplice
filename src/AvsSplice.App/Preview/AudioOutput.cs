using AvsSplice.FrameServer;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AvsSplice.App.Preview;

/// <summary>
/// Plays a script's audio from a given sample position via WASAPI (shared mode).
/// A feeder thread pulls float samples from the host into a buffer; the device position
/// is the master clock for playback.
///
/// Creating (initialising) a WASAPI client costs ~250–350 ms, so it is done once
/// (<see cref="Prepare"/> on a background thread) and the client is then kept for the
/// whole script: pause/resume only stops and restarts the device plus refills the buffer.
/// </summary>
internal sealed class AudioOutput : IDisposable
{
    private const double TargetBufferSeconds = 0.5;
    private const int ChunkSamples = 4800;

    private FrameServerClient _client;
    private ScriptInfo _info;
    private readonly BufferedWaveProvider _buffer;
    private readonly WasapiOut? _out;
    private readonly Thread _feeder;
    private readonly CancellationTokenSource _cts = new();

    private long _startSample;
    private long _nextSample;
    private long _positionBaseline;
    private bool _started;
    private volatile bool _feeding;
    private readonly AutoResetEvent _feedWake = new(false);
    /// <summary>Guards the buffer and the sample counters against a feeder chunk landing
    /// while <see cref="Start"/> clears and refills the buffer.</summary>
    private readonly object _fillLock = new();

    private readonly int _bytesPerSampleFrame;

    public event Action<Exception>? Failed;

    /// <summary>Creates the object and its buffer. Call <see cref="Prepare"/> on a
    /// background thread before using it (initialising the device is the slow part).</summary>
    public AudioOutput(FrameServerClient client, ScriptInfo info, float volume)
    {
        _client = client;
        _info = info;
        var format = WaveFormat.CreateIeeeFloatWaveFormat(info.AudioRate, info.AudioChannels);
        _bytesPerSampleFrame = 4 * info.AudioChannels;
        _buffer = new BufferedWaveProvider(format)
        {
            BufferDuration = TimeSpan.FromSeconds(2),
            DiscardOnBufferOverflow = false,
            ReadFully = true, // play silence on underrun rather than stopping
        };
        _out = new WasapiOut(AudioClientShareMode.Shared, useEventSync: true, latency: 80);
        _out.PlaybackStopped += (_, e) =>
        {
            if (e.Exception != null && !_cts.IsCancellationRequested) Failed?.Invoke(e.Exception);
        };
        _out.Volume = Math.Clamp(volume, 0f, 1f);
        _feeder = new Thread(FeedLoop) { IsBackground = true, Name = "Audio feeder" };
    }

    /// <summary>Initialises the WASAPI client (~250–350 ms). Background thread only.</summary>
    public void Prepare()
    {
        _out!.Init(_buffer);
        _feeder.Start();
    }

    /// <summary>True if this output can play another script's audio without a new device.</summary>
    public bool Matches(ScriptInfo info) =>
        info.AudioRate == _info.AudioRate && info.AudioChannels == _info.AudioChannels;

    /// <summary>Points the (paused) output at the script that is now open.</summary>
    public void Rebind(FrameServerClient client, ScriptInfo info)
    {
        _client = client;
        _info = info;
    }

    /// <summary>Starts playback at <paramref name="startSample"/> (cheap: no device init).</summary>
    public void Start(long startSample)
    {
        var output = _out ?? throw new InvalidOperationException("Audio output not prepared");
        _feeding = false;
        lock (_fillLock)
        {
            _startSample = startSample;
            _nextSample = 0;
            _buffer.ClearBuffer();
            // Pre-fill before starting so playback doesn't begin with an underrun.
            Fill(TargetBufferSeconds / 2, requireFeeding: false);
            _positionBaseline = output.GetPosition();
            _started = true;
        }
        _feeding = true;
        _feedWake.Set();
        output.Play();
    }

    /// <summary>Stops the clock and the device but keeps the WASAPI client for the next <see cref="Start"/>.</summary>
    public void Pause()
    {
        if (!_started) return;
        _feeding = false;
        _feedWake.Set();
        _started = false;
        try { _out?.Pause(); } catch { /* device gone */ }
    }

    /// <summary>True between <see cref="Start"/> and <see cref="Pause"/>.</summary>
    public bool IsRunning => _started;

    public float Volume
    {
        get => _out?.Volume ?? 0f;
        set { if (_out != null) _out.Volume = Math.Clamp(value, 0f, 1f); }
    }

    /// <summary>Seconds of audio actually played by the device since the last <see cref="Start"/>.</summary>
    public double PlayedSeconds
    {
        get
        {
            var output = _out;
            if (output == null || !_started) return 0;
            long played = output.GetPosition() - _positionBaseline;
            return played <= 0 ? 0 : (double)played / output.OutputWaveFormat.AverageBytesPerSecond;
        }
    }

    private void FeedLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (!_feeding)
                {
                    _feedWake.WaitOne(50);
                    continue;
                }
                if (_buffer.BufferedDuration.TotalSeconds < TargetBufferSeconds)
                    Fill(TargetBufferSeconds);
                else
                    Thread.Sleep(15);
            }
        }
        catch (Exception ex) when (!_cts.IsCancellationRequested)
        {
            Failed?.Invoke(ex);
        }
        catch
        {
            // Shutting down.
        }
    }

    private float[] _samples = [];
    private byte[] _bytes = [];

    private void Fill(double untilSeconds, bool requireFeeding = true)
    {
        lock (_fillLock)
        {
            while ((!requireFeeding || _feeding) && !_cts.IsCancellationRequested
                   && _buffer.BufferedDuration.TotalSeconds < untilSeconds)
            {
                long pos = _startSample + _nextSample;
                int count = ChunkSamples;
                // Past the end: feed silence (AviSynth would too) – playback stops on video end.
                if (_samples.Length < count * _info.AudioChannels) _samples = new float[count * _info.AudioChannels];
                int got;
                if (pos < _info.AudioSampleCount)
                {
                    count = (int)Math.Min(count, _info.AudioSampleCount - pos);
                    got = _client.GetAudio(pos, count, _samples);
                }
                else
                {
                    Array.Clear(_samples);
                    got = count;
                }
                int byteCount = got * _bytesPerSampleFrame;
                if (_bytes.Length < byteCount) _bytes = new byte[byteCount];
                Buffer.BlockCopy(_samples, 0, _bytes, 0, byteCount);
                _buffer.AddSamples(_bytes, 0, byteCount);
                _nextSample += got;
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _feeding = false;
        _feedWake.Set();
        try { _out?.Stop(); } catch { /* ignore */ }
        if (_feeder.IsAlive) _feeder.Join(1000);
        _out?.Dispose();
        _feedWake.Dispose();
    }
}
