// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Buffers;
using System.Windows;
using AvsSplice.Avs;
using AvsSplice.Core.Generation;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Preview;

/// <summary>
/// Measures the pixels <c>Subtitle()</c> paints by evaluating a one-frame AviSynth script.
/// This keeps the preview selection box exactly around the rendered text (including the
/// outline) without re-rendering the timeline. Results are cached by style and position.
/// </summary>
internal sealed class TextBoundsMeasurer : IDisposable
{
    private ScriptEnvironment? _env;
    private bool _unavailable;
    private readonly Dictionary<Key, Rect?> _cache = [];

    /// <summary>
    /// The X/Y Subtitle uses when the item leaves them empty: 8 px in from the chosen
    /// horizontal edge, and the top/middle/bottom row of the frame (bottom is H-2, as AviSynth does).
    /// </summary>
    internal static Point DefaultAnchor(TextItem text, int frameWidth, int frameHeight)
    {
        int align = Math.Clamp(text.Align, 1, 9);
        int column = (align - 1) % 3; // 0 left, 1 centre, 2 right
        int row = (align - 1) / 3;    // 0 bottom, 1 middle, 2 top
        double x = column switch
        {
            0 => 8,
            1 => frameWidth / 2.0,
            _ => frameWidth - 8,
        };
        double y = row switch
        {
            0 => frameHeight - 2,
            1 => frameHeight / 2.0,
            _ => 0,
        };
        return new Point(text.X ?? x, text.Y ?? y);
    }

    /// <summary>Bounds in project pixels, or null if the text/outline paints nothing (or measuring is unavailable).</summary>
    public Rect? Measure(TextItem text, int frameWidth, int frameHeight)
    {
        if (_unavailable || text.Text.Length == 0 || text.Size <= 0 || frameWidth <= 0 || frameHeight <= 0)
            return null;

        var anchor = DefaultAnchor(text, frameWidth, frameHeight);
        var key = new Key(text.Text, text.Font, text.Size, text.Bold, text.Italic,
            Math.Clamp(text.Align, 1, 9), text.HaloColor is not null,
            anchor.X, anchor.Y, frameWidth, frameHeight);
        if (_cache.TryGetValue(key, out var cached)) return cached;

        Rect? result = null;
        try
        {
            _env ??= new ScriptEnvironment();
        }
        catch
        {
            _unavailable = true;
            return null;
        }

        try
        {
            result = MeasureCore(key);
        }
        catch
        {
            // A bad font/text or a transient script error: keep the anchor usable and retry later.
            try { _env?.Dispose(); } catch { /* ignore */ }
            _env = null;
        }

        if (_cache.Count >= 64) _cache.Clear();
        _cache[key] = result;
        return result;
    }

    private Rect? MeasureCore(Key key)
    {
        string script = BuildScript(key);
        using var clip = _env!.Eval(script);
        if (!clip.IsBgr32 || clip.Info.Width <= 0 || clip.Info.Height <= 0) return null;

        int w = clip.Info.Width, h = clip.Info.Height, stride = w * 4;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(stride * h);
        try
        {
            clip.CopyFrameBgra(0, buffer, stride);
            int left = w, top = h, right = -1, bottom = -1;
            for (int y = 0; y < h; y++)
            {
                int row = y * stride;
                for (int x = 0; x < w; x++)
                {
                    int i = row + x * 4;
                    // Measurement draws the text/halo in white on a black clip.
                    if (buffer[i] + buffer[i + 1] + buffer[i + 2] <= 24) continue;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
            }
            if (right < left || bottom < top) return null;
            return new Rect(left, top, right - left + 1, bottom - top + 1);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string BuildScript(Key key)
    {
        string text = key.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        bool multiline = text.Contains('\n');
        var args = new List<string> { AvsSyntax.QuoteAny(text.Replace("\n", "\\n")) };
        args.Add($"x={AvsSyntax.Float(key.X)}");
        args.Add($"y={AvsSyntax.Float(key.Y)}");
        args.Add("first_frame=0");
        args.Add("last_frame=0");
        args.Add($"font={AvsSyntax.QuoteAny(key.Font)}");
        args.Add($"size={AvsSyntax.Float(key.Size)}");
        // With an outline: black text + white halo measures the outline's outer edge.
        // Without: white text + disabled halo.
        args.Add(key.Halo ? "text_color=$000000" : "text_color=$FFFFFF");
        args.Add(key.Halo ? "halo_color=$FFFFFF" : "halo_color=$FF000000");
        args.Add($"align={key.Align}");
        if (multiline) args.Add("lsp=0");
        if (!key.Bold) args.Add("bold=false");
        if (key.Italic) args.Add("italic=true");
        if (text.Any(c => c > 127) || key.Font.Any(c => c > 127)) args.Add("utf8=true");

        return $"BlankClip(width={key.Width}, height={key.Height}, color=$000000, pixel_type=\"RGB32\")" +
               $".Subtitle({string.Join(", ", args)})";
    }

    private readonly record struct Key(
        string Text, string Font, double Size, bool Bold, bool Italic, int Align,
        bool Halo, double X, double Y, int Width, int Height);

    public void Dispose()
    {
        try { _env?.Dispose(); } catch { /* ignore */ }
        _env = null;
    }
}
