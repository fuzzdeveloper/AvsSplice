using System.Globalization;

namespace AvsEditor.Core.Generation;

/// <summary>Helpers for emitting AviSynth literals safely.</summary>
public static class AvsSyntax
{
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

    public static string Float(double v) => v.ToString("0.0####", CultureInfo.InvariantCulture);

    public static string Bool(bool b) => b ? "true" : "false";

    /// <summary>Makes text safe for a single-line '#' comment.</summary>
    public static string Comment(string s) => s.Replace('\r', ' ').Replace('\n', ' ');
}
