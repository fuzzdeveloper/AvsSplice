// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using AvsSplice.Avs;
using AvsSplice.Core.Model;

namespace AvsSplice.Core.Generation;

/// <summary>Measures unclipped Subtitle coverage and reserves rotation space about its anchor.</summary>
internal static class TextCanvas
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, int> Cache = [];

    public static int Radius(TextItem text, double phaseX, double phaseY)
    {
        // Position and colours do not affect the required canvas; fractional pixel phase does.
        string key = ScriptGenerator.SubtitleCall(text, 0, 0, asMask: true, localX: phaseX, localY: phaseY);
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out int cached)) return cached;
            using var env = new ScriptEnvironment();
            for (int half = 128; half <= 2048; half *= 2)
            {
                int size = half * 2 + 1;
                string call = ScriptGenerator.SubtitleCall(text, 0, 0, asMask: true,
                    localX: half + phaseX, localY: half + phaseY);
                using var clip = env.Eval($"BlankClip(width={size}, height={size}, length=1, pixel_type=\"RGB32\", color=$000000).{call}");
                byte[] pixels = new byte[size * size * 4];
                clip.CopyFrameBgra(0, pixels, size * 4);
                double distanceSquared = 0;
                bool touchesEdge = false;
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        int i = (y * size + x) * 4;
                        if (pixels[i] == 0 && pixels[i + 1] == 0 && pixels[i + 2] == 0) continue;
                        touchesEdge |= x < 4 || y < 4 || x >= size - 4 || y >= size - 4;
                        double dx = x - half, dy = y - half;
                        distanceSquared = Math.Max(distanceSquared, dx * dx + dy * dy);
                    }
                if (touchesEdge) continue;
                int radius = Math.Max(8, (int)Math.Ceiling(Math.Sqrt(distanceSquared)) + 8);
                if (Cache.Count >= 64) Cache.Clear();
                Cache[key] = radius;
                return radius;
            }
            throw new InvalidOperationException("Text is too large to measure on a 4097-pixel canvas. Reduce its size or split the title.");
        }
    }
}
