// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Text;

namespace AvsSplice.Core.Generation;

/// <summary>Helpers for emitting AviSynth literals and identifiers safely.</summary>
public static class AvsSyntax
{
    public const string Prefix = "avssplice_";

    /// <summary>
    /// Converts free-form text (a file stem or group label) into a lowercase ASCII AviSynth
    /// identifier part: runs of non-alphanumeric characters become a single <c>_</c>, trimmed from
    /// both ends. Returns empty when no ASCII letters or digits remain.
    /// </summary>
    public static string SanitizeIdentifierPart(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length);
        bool pendingSep = false;
        foreach (char c in text)
        {
            if (char.IsAsciiLetterOrDigit(c))
            {
                if (pendingSep && sb.Length > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
                pendingSep = false;
            }
            else if (sb.Length > 0)
            {
                pendingSep = true;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Quotes a string literal. AviSynth has no escape sequences in "…" strings, so text
    /// containing a double quote is emitted with triple quotes.
    /// </summary>
    public static string Quote(string s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!s.Contains('"')) return "\"" + s + "\"";
        if (!s.Contains("\"\"\"") && !s.EndsWith('"')) return "\"\"\"" + s + "\"\"\"";
        throw new ArgumentException($"Text cannot be represented as an AviSynth string literal: {s}");
    }

    /// <summary>Hex colour literal, e.g. $000000.</summary>
    /// <summary>Like <see cref="Quote"/> but works for any text, using Chr(34) for double quotes.</summary>
    public static string QuoteAny(string s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (!s.Contains('"')) return "\"" + s + "\"";
        return string.Join(" + Chr(34) + ", s.Split('"').Select(part => "\"" + part + "\""));
    }

    public static string Color(int rgb) => "$" + (rgb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);

    /// <summary>
    /// Subtitle colour literal. Its top byte is transparency (00 = opaque, FF = fully transparent),
    /// the opposite of an alpha-plane sample, so one opacity value covers the text and its outline.
    /// Full opacity keeps the shorter, unchanged $RRGGBB form.
    /// </summary>
    public static string SubtitleColor(int rgb, double opacity) =>
        opacity >= 1
            ? Color(rgb)
            : "$" + ((int)Math.Round((1 - Math.Clamp(opacity, 0, 1)) * 255))
                .ToString("X2", CultureInfo.InvariantCulture) + (rgb & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);

    public static string Float(double v) => v.ToString("0.0####", CultureInfo.InvariantCulture);

    public static string Bool(bool b) => b ? "true" : "false";

    /// <summary>Makes text safe for a single-line '#' comment.</summary>
    public static string Comment(string s) => s.Replace('\r', ' ').Replace('\n', ' ');
}
