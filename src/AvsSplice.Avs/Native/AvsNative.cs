using System.Runtime.InteropServices;

namespace AvsSplice.Avs.Native;

/// <summary>
/// Raw bindings to the AviSynth+ C API (avisynth_c.h, interface 11).
/// x64 only: on Windows x64 there is a single calling convention (cdecl == stdcall).
/// Struct-by-value AVS_Value arguments/returns (16 bytes) are marshalled per the x64 ABI.
/// </summary>
internal static unsafe partial class AvsNative
{
    public const string Dll = "AviSynth";

    // ---- Environment -------------------------------------------------------
    [LibraryImport(Dll, EntryPoint = "avs_create_script_environment")]
    public static partial nint CreateScriptEnvironment(int version);

    [LibraryImport(Dll, EntryPoint = "avs_delete_script_environment")]
    public static partial void DeleteScriptEnvironment(nint env);

    [LibraryImport(Dll, EntryPoint = "avs_get_error")]
    public static partial nint GetError(nint env);

    [LibraryImport(Dll, EntryPoint = "avs_check_version")]
    public static partial int CheckVersion(nint env, int version);

    [LibraryImport(Dll, EntryPoint = "avs_invoke")]
    public static partial AvsValue Invoke(nint env, byte* name, AvsValue args, byte** argNames);

    [LibraryImport(Dll, EntryPoint = "avs_set_working_dir")]
    public static partial int SetWorkingDir(nint env, byte* dir);

    [LibraryImport(Dll, EntryPoint = "avs_set_memory_max")]
    public static partial int SetMemoryMax(nint env, int mb);

    // ---- Values ------------------------------------------------------------
    [LibraryImport(Dll, EntryPoint = "avs_release_value")]
    public static partial void ReleaseValue(AvsValue value);

    [LibraryImport(Dll, EntryPoint = "avs_copy_value")]
    public static partial void CopyValue(AvsValue* dest, AvsValue src);

    [LibraryImport(Dll, EntryPoint = "avs_take_clip")]
    public static partial nint TakeClip(AvsValue value, nint env);

    [LibraryImport(Dll, EntryPoint = "avs_set_to_clip")]
    public static partial void SetToClip(AvsValue* value, nint clip);

    [LibraryImport(Dll, EntryPoint = "avs_set_to_string")]
    public static partial void SetToString(AvsValue* value, byte* str);

    [LibraryImport(Dll, EntryPoint = "avs_val_is_clip")]
    public static partial int ValIsClip(AvsValue v);

    [LibraryImport(Dll, EntryPoint = "avs_val_is_error")]
    public static partial int ValIsError(AvsValue v);

    [LibraryImport(Dll, EntryPoint = "avs_get_as_error")]
    public static partial nint GetAsError(AvsValue v);

    // ---- Clips -------------------------------------------------------------
    [LibraryImport(Dll, EntryPoint = "avs_release_clip")]
    public static partial void ReleaseClip(nint clip);

    [LibraryImport(Dll, EntryPoint = "avs_clip_get_error")]
    public static partial nint ClipGetError(nint clip);

    [LibraryImport(Dll, EntryPoint = "avs_get_video_info")]
    public static partial AvsVideoInfo* GetVideoInfo(nint clip);

    [LibraryImport(Dll, EntryPoint = "avs_get_frame")]
    public static partial nint GetFrame(nint clip, int n);

    [LibraryImport(Dll, EntryPoint = "avs_get_audio")]
    public static partial int GetAudio(nint clip, void* buf, long start, long count);

    [LibraryImport(Dll, EntryPoint = "avs_bits_per_component")]
    public static partial int BitsPerComponent(AvsVideoInfo* vi);

    // ---- Frames ------------------------------------------------------------
    [LibraryImport(Dll, EntryPoint = "avs_release_video_frame")]
    public static partial void ReleaseVideoFrame(nint frame);

    [LibraryImport(Dll, EntryPoint = "avs_get_pitch_p")]
    public static partial int GetPitch(nint frame, int plane);

    [LibraryImport(Dll, EntryPoint = "avs_get_row_size_p")]
    public static partial int GetRowSize(nint frame, int plane);

    [LibraryImport(Dll, EntryPoint = "avs_get_height_p")]
    public static partial int GetHeight(nint frame, int plane);

    [LibraryImport(Dll, EntryPoint = "avs_get_read_ptr_p")]
    public static partial byte* GetReadPtr(nint frame, int plane);
}

/// <summary>AVS_Value: short type; short array_size; 8-byte union. 16 bytes on x64.</summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
internal unsafe struct AvsValue
{
    [FieldOffset(0)] public short Type;      // 'a','c','b','i','f','d','s','v','l','n','e'
    [FieldOffset(2)] public short ArraySize;
    [FieldOffset(8)] public nint Pointer;    // clip / string / array
    [FieldOffset(8)] public int Integer;
    [FieldOffset(8)] public byte Boolean;

    public static AvsValue Void => new() { Type = (short)'v' };

    /// <summary>A non-owning array value pointing at caller-owned elements (stack/pinned).</summary>
    public static AvsValue Array(AvsValue* elements, int count) =>
        new() { Type = (short)'a', ArraySize = (short)count, Pointer = (nint)elements };

    /// <summary>A non-owning string value; the bytes must outlive the call.</summary>
    public static AvsValue String(byte* utf8OrAnsi) => new() { Type = (short)'s', Pointer = (nint)utf8OrAnsi };
}

[StructLayout(LayoutKind.Sequential)]
public struct AvsVideoInfo
{
    public int Width, Height;
    public uint FpsNumerator, FpsDenominator;
    public int NumFrames;
    public int PixelType;
    public int AudioSamplesPerSecond;
    public int SampleType;
    public long NumAudioSamples;
    public int NChannels;
    public int ImageType;

    public readonly bool HasVideo => Width != 0;
    public readonly bool HasAudio => AudioSamplesPerSecond != 0;
}

public static class AvsConstants
{
    public const int InterfaceVersion = 11;   // AVISYNTH_INTERFACE_VERSION in 3.7.4 SDK
    public const int ClassicInterfaceVersion = 6;

    // Planes
    public const int PlanarY = 1 << 0, PlanarU = 1 << 1, PlanarV = 1 << 2, PlanarA = 1 << 4;
    public const int PlanarR = 1 << 5, PlanarG = 1 << 6, PlanarB = 1 << 7;

    // Sample types
    public const int SampleInt8 = 1, SampleInt16 = 2, SampleInt24 = 4, SampleInt32 = 8, SampleFloat = 16;

    // Colour-space flags (subset)
    public const int CsBgr = 1 << 28, CsYuv = 1 << 29, CsInterleaved = 1 << 30;
    public const int CsBgr32 = (1 << 1) | CsBgr | CsInterleaved;

    public static int BytesPerSample(int sampleType) => sampleType switch
    {
        SampleInt8 => 1,
        SampleInt16 => 2,
        SampleInt24 => 3,
        SampleInt32 => 4,
        SampleFloat => 4,
        _ => 0,
    };
}
