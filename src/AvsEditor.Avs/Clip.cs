using AvsEditor.Avs.Native;

namespace AvsEditor.Avs;

/// <summary>A reference to an AviSynth clip. Must be disposed before its environment.</summary>
public sealed unsafe class Clip : IDisposable
{
    private readonly ScriptEnvironment _env;
    private nint _clip;

    internal Clip(ScriptEnvironment env, nint clip)
    {
        _env = env;
        _clip = clip;
        var vi = AvsNative.GetVideoInfo(clip);
        Info = *vi;
        BitsPerComponent = Info.HasVideo ? AvsNative.BitsPerComponent(vi) : 0;
    }

    /// <summary>8, 10, 12, 14, 16 or 32 (float). 0 if the clip has no video.</summary>
    public int BitsPerComponent { get; }

    public bool IsYuv => (Info.PixelType & AvsConstants.CsYuv) != 0;
    public bool IsRgb => (Info.PixelType & AvsConstants.CsBgr) != 0;
    public bool IsFloatAudio => Info.SampleType == AvsConstants.SampleFloat;

    internal nint Handle => _clip != 0 ? _clip : throw new ObjectDisposedException(nameof(Clip));

    public AvsVideoInfo Info { get; }

    public bool IsBgr32 => Info.PixelType == AvsConstants.CsBgr32;

    /// <summary>
    /// Copy frame <paramref name="n"/> of a packed BGR32 clip into a top-down BGRA buffer.
    /// AviSynth packed RGB is stored bottom-up, so rows are flipped here.
    /// </summary>
    public void CopyFrameBgra(int n, Span<byte> dest, int destStride)
    {
        if (!IsBgr32) throw new InvalidOperationException("Clip is not RGB32; convert it before reading BGRA.");
        var frame = AvsNative.GetFrame(Handle, n);
        try
        {
            var err = ScriptEnvironment.ErrorToString(AvsNative.ClipGetError(Handle));
            if (err != null) throw new AvisynthException(err);
            if (frame == 0) throw new AvisynthException($"GetFrame({n}) returned no frame");

            // Packed formats: plane argument 0 means "the only plane".
            int pitch = AvsNative.GetPitch(frame, 0);
            int rowSize = AvsNative.GetRowSize(frame, 0);
            int height = AvsNative.GetHeight(frame, 0);
            byte* src = AvsNative.GetReadPtr(frame, 0);
            int copy = Math.Min(rowSize, destStride);
            if ((long)destStride * height > dest.Length)
                throw new ArgumentException("Destination buffer too small", nameof(dest));

            for (int y = 0; y < height; y++)
            {
                var srcRow = new ReadOnlySpan<byte>(src + (long)(height - 1 - y) * pitch, copy);
                srcRow.CopyTo(dest.Slice(y * destStride, copy));
            }
        }
        finally
        {
            if (frame != 0) AvsNative.ReleaseVideoFrame(frame);
        }
    }

    /// <summary>Bytes per sample frame (all channels) for the clip's native audio format.</summary>
    public int BytesPerAudioFrame => AvsConstants.BytesPerSample(Info.SampleType) * Info.NChannels;

    /// <summary>
    /// Read <paramref name="count"/> samples (per channel) starting at <paramref name="start"/>
    /// into <paramref name="dest"/>, interleaved, in the clip's native sample type.
    /// Out-of-range regions are returned as silence by AviSynth.
    /// </summary>
    public void GetAudio(long start, long count, Span<byte> dest)
    {
        if (!Info.HasAudio) throw new InvalidOperationException("Clip has no audio");
        long needed = count * BytesPerAudioFrame;
        if (needed > dest.Length) throw new ArgumentException("Destination buffer too small", nameof(dest));
        fixed (byte* p = dest)
        {
            int rc = AvsNative.GetAudio(Handle, p, start, count);
            var err = ScriptEnvironment.ErrorToString(AvsNative.ClipGetError(Handle));
            if (err != null) throw new AvisynthException(err);
            if (rc != 0) throw new AvisynthException($"GetAudio failed ({rc})");
        }
    }

    public void Dispose()
    {
        if (_clip != 0)
        {
            AvsNative.ReleaseClip(_clip);
            _clip = 0;
        }
    }
}
