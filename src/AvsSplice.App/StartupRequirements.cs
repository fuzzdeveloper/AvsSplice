// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;

namespace AvsSplice.App;

/// <summary>One non-fatal startup warning for missing minimum dependencies.</summary>
internal static class StartupRequirements
{
    public static string? Check() => Message(
        AvisynthAvailable(), Tools.Ffmpeg != null, Tools.Ffprobe != null,
        Tools.Ffms2 != null, Tools.Lsmash != null);

    internal static bool AvisynthAvailable()
    {
        try
        {
            // Check the same native loader and interface version used by preview, without
            // evaluating scripts, loading source plugins or decoding any media.
            using var env = new ScriptEnvironment();
            return true;
        }
        catch (Exception)
        {
            return false; // Missing/wrong-architecture DLL, incompatible runtime or environment error.
        }
    }

    internal static string? Message(bool avisynth, bool ffmpeg, bool ffprobe, bool ffms2, bool lsmash)
    {
        var missing = new List<string>();
        if (!avisynth) missing.Add("AviSynth+ 3.7.4 or newer (64-bit)");
        if (!ffmpeg) missing.Add("FFmpeg (ffmpeg.exe)");
        if (!ffprobe) missing.Add("FFprobe (ffprobe.exe)");
        if (!ffms2 && !lsmash) missing.Add("A source plugin: FFMS2 or L-SMASH");
        return missing.Count == 0 ? null :
            "Missing or unavailable requirements:\n\n" + string.Join("\n", missing.Select(s => "• " + s)) +
            "\n\nInstall the missing components. Tool and plugin paths can be set in File → Options.\nYou can continue, but affected features will not work.";
    }
}
