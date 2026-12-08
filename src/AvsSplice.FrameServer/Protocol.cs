// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text;

namespace AvsSplice.FrameServer;

/// <summary>
/// Wire protocol between the app (pipe server) and the AviSynth host process (pipe client).
/// Every message is: int32 payload length, then payload. Payload starts with a one-byte code.
/// Bulk data (frames, audio) goes through a shared-memory section created by the host.
/// </summary>
public static class Protocol
{
    public const int Version = 1;

    public enum Command : byte
    {
        Hello = 1,      // -> Ok(int version)
        Open = 2,       // string path, string workingDir, int matrix -> Ok(ScriptInfo) | Error
        GetFrame = 3,   // int n -> Ok (BGRA in shared memory at VideoOffset) | Error
        GetAudio = 4,   // long start, int count -> Ok (float32 interleaved at AudioOffset) | Error
        Close = 5,      // -> Ok
        Shutdown = 6,   // -> (no reply; host exits)
    }

    public enum Status : byte { Ok = 0, Error = 1 }

    public static void WriteMessage(Stream s, Action<BinaryWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true)) body(w);
        var len = (int)ms.Length;
        Span<byte> hdr = stackalloc byte[4];
        BitConverter.TryWriteBytes(hdr, len);
        s.Write(hdr);
        s.Write(ms.GetBuffer(), 0, len);
        s.Flush();
    }

    /// <summary>Reads one message; returns null on clean end-of-stream.</summary>
    public static BinaryReader? ReadMessage(Stream s)
    {
        Span<byte> hdr = stackalloc byte[4];
        if (!ReadExactly(s, hdr)) return null;
        int len = BitConverter.ToInt32(hdr);
        if (len < 0 || len > 64 * 1024 * 1024) throw new InvalidDataException($"Bad message length {len}");
        var buf = new byte[len];
        if (!ReadExactly(s, buf)) return null;
        return new BinaryReader(new MemoryStream(buf), Encoding.UTF8);
    }

    private static bool ReadExactly(Stream s, Span<byte> buf)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = s.Read(buf[read..]);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}

/// <summary>Description of an opened script as seen by the preview (after preview conversions).</summary>
public sealed record ScriptInfo(
    int Width,
    int Height,
    uint FpsNumerator,
    uint FpsDenominator,
    int FrameCount,
    bool HasVideo,
    bool HasAudio,
    int AudioRate,
    int AudioChannels,
    long AudioSampleCount,
    string SourceFormat,
    string SharedMemoryName,
    long VideoOffset,
    long AudioOffset,
    int MaxAudioSamplesPerRequest)
{
    public double Fps => FpsDenominator == 0 ? 0 : (double)FpsNumerator / FpsDenominator;
    public int FrameStride => Width * 4;
    public int FrameBytes => FrameStride * Height;

    public void Write(BinaryWriter w)
    {
        w.Write(Width); w.Write(Height); w.Write(FpsNumerator); w.Write(FpsDenominator);
        w.Write(FrameCount); w.Write(HasVideo); w.Write(HasAudio); w.Write(AudioRate);
        w.Write(AudioChannels); w.Write(AudioSampleCount); w.Write(SourceFormat);
        w.Write(SharedMemoryName); w.Write(VideoOffset); w.Write(AudioOffset);
        w.Write(MaxAudioSamplesPerRequest);
    }

    public static ScriptInfo Read(BinaryReader r) => new(
        r.ReadInt32(), r.ReadInt32(), r.ReadUInt32(), r.ReadUInt32(),
        r.ReadInt32(), r.ReadBoolean(), r.ReadBoolean(), r.ReadInt32(),
        r.ReadInt32(), r.ReadInt64(), r.ReadString(),
        r.ReadString(), r.ReadInt64(), r.ReadInt64(),
        r.ReadInt32());
}

/// <summary>How YUV is converted to RGB for display.</summary>
public enum PreviewMatrix
{
    /// <summary>Rec.709 for HD (height &gt;= 720), Rec.601 otherwise – what most players assume for untagged video.</summary>
    Auto,
    Rec601,
    Rec709,
    PcRec601,
    PcRec709,
}
