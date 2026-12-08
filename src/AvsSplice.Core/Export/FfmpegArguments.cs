// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Text;

namespace AvsSplice.Core.Export;

/// <summary>Double-quoted, Windows-style argument splitting; no shell or extra inputs/outputs.</summary>
public static class FfmpegArguments
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "-i", "-f", "-map", "-map_channel", "-map_metadata", "-map_chapters", "-progress",
        "-y", "-n", "-stdin", "-nostdin", "-hide_banner", "-loglevel", "-v", "-report",
        "-c", "-codec", "-vcodec", "-acodec", "-vn", "-an", "-sn", "-dn",
        "-ss", "-sseof", "-t", "-to", "-frames", "-vframes", "-aframes",
        "-fs", "-target", "-attach", "-dump_attachment", "-filter_complex", "-filter_complex_script",
        "-pass", "-passlogfile", "-stats", "-nostats", "-stats_period",
    };
    private static readonly HashSet<string> Flags = new(StringComparer.Ordinal) { "-shortest", "-bitexact" };

    public static IReadOnlyList<string> Parse(string text)
    {
        var args = new List<string>();
        var token = new StringBuilder();
        bool quoted = false, started = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '\\')
            {
                int start = i;
                while (i < text.Length && text[i] == '\\') i++;
                int count = i - start;
                if (i < text.Length && text[i] == '"')
                {
                    token.Append('\\', count / 2);
                    if (count % 2 == 1) token.Append('"'); else quoted = !quoted;
                }
                else { token.Append('\\', count); i--; }
                started = true;
            }
            else if (ch == '"') { quoted = !quoted; started = true; }
            else if (char.IsWhiteSpace(ch) && !quoted)
            {
                if (started) { args.Add(token.ToString()); token.Clear(); started = false; }
            }
            else { token.Append(ch); started = true; }
        }
        if (quoted) throw new InvalidOperationException("Additional arguments contain an unclosed double quote.");
        if (started) args.Add(token.ToString());
        for (int i = 0; i < args.Count; i++)
        {
            string option = args[i];
            string key = option.Split(':', '=')[0];
            if (!option.StartsWith('-') || option == "-")
                throw new InvalidOperationException("Additional arguments must be output options, not file names.");
            if (Reserved.Contains(key) || key.StartsWith("-no", StringComparison.Ordinal) && Reserved.Contains("-" + key[3..]))
                throw new InvalidOperationException($"The app manages {option}; use the export controls instead.");
            if (Flags.Contains(key) || option.Contains('=')) continue;
            if (++i == args.Count || args[i].StartsWith('-') && !double.TryParse(args[i],
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
                throw new InvalidOperationException($"Additional option {option} needs a value.");
        }
        return args;
    }
}
