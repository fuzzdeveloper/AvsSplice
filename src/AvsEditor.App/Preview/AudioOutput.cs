using AvsEditor.FrameServer;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AvsEditor.App.Preview;

/// <summary>
/// Plays a script's audio from a given sample position via WASAPI (shared mode).
/// A feeder thread pulls float samples from the host into a buffer; the device position
/// is the master clock for playback.
/// </summary>
internal sealed class AudioOutput : IDisposable
{
    private const double TargetBufferSeconds = 0.5;
    private const int ChunkSamples = 4800;

    private readonly FrameServerClient _client;
    private readonly ScriptInfo _info;
    private readonly BufferedWaveProvider _buffer;
    private readonly WasapiOut _out;
    private readonly Thread _feeder;
    private readonly CancellationTokenSource _cts = new();
    private readonly long _startSample;
    private readonly int _bytesPerSampleFrame;

    public event Action<Exception>? Failed;

    public AudioOutput(FrameServerClient client, ScriptInfo info, long startSample, float volume)
    {
        _client = client;
        _info = info;
        _startSample = startSample;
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
        _out.Init(_buffer);
        _out.Volume = Math.Clamp(volume, 0f, 1f);

        // Pre-fill before starting so playback doesn't begin with an underrun.
        Fill(TargetBufferSeconds / 2);
        _feeder = new Thread(FeedLoop) { IsBackground = true, Name = "Audio feeder" };
    }

    private long _nextSample;

    public void Start()
    {
        _feeder.Start();
        _out.Play();
    }

    public float Volume
    {
        get => _out.Volume;
        set => _out.Volume = Math.Clamp(value, 0f, 1f);
    }

    /// <summary>Seconds of audio actually played by the device since Start.</summary>
    public double PlayedSeconds =>
        (double)_out.GetPosition() / _out.OutputWaveFormat.AverageBytesPerSecond;

    private void FeedLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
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

    private void Fill(double untilSeconds)
    {
        while (_buffer.BufferedDuration.TotalSeconds < untilSeconds && !_cts.IsCancellationRequested)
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

    public void Dispose()
    {
        _cts.Cancel();
        try { _out.Stop(); } catch { /* ignore */ }
        if (_feeder.IsAlive) _feeder.Join(1000);
        _out.Dispose();
    }
}
