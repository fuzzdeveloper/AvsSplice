// SPDX-License-Identifier: GPL-2.0-or-later
// Copyright (C) 2026 fuzzdeveloper

using System.Globalization;
using System.Text.Json;
using AvsSplice.Automation.Contracts;
using AvsSplice.Core.Model;

namespace AvsSplice.App.Automation;

internal sealed class OperationException(string message, string? reason = null) : Exception(message)
{
    public string? Reason { get; } = reason;
}

/// <summary>Strict input parsing helpers for automation commands and operation arguments.</summary>
internal static class AutomationJson
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static JsonElement RequireObject(JsonElement? value, string context)
    {
        if (value is not { } v || v.ValueKind != JsonValueKind.Object)
            throw new OperationException($"{context} must be a JSON object.");
        return v;
    }

    public static void RejectUnknown(JsonElement obj, params string[] allowed)
    {
        foreach (var property in obj.EnumerateObject())
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                throw new OperationException(allowed.Length == 0
                    ? $"Unknown field '{property.Name}'. This object accepts no fields."
                    : $"Unknown field '{property.Name}'. Allowed fields: {string.Join(", ", allowed)}.");
    }

    public static bool Has(JsonElement obj, string name) => obj.TryGetProperty(name, out _);

    public static void EnsureNonNullWhenPresent(JsonElement obj, params string[] names)
    {
        foreach (string name in names)
            if (obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Null)
                throw new OperationException($"{name} cannot be null.");
    }

    public static TEnum ReadEnumElement<TEnum>(JsonElement value, string name) where TEnum : struct, Enum
    {
        if (value.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return ParseEnumValue<TEnum>(value.GetString()!, name);
    }

    public static bool TryGetNonNull(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null) return true;
        value = default;
        return false;
    }

    public static string RequireString(JsonElement obj, string name)
    {
        if (!TryGetNonNull(obj, name, out var v))
            throw new OperationException($"{name} is required and must be a string.");
        if (v.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return v.GetString()!;
    }

    public static string? OptionalString(JsonElement obj, string name)
    {
        if (!TryGetNonNull(obj, name, out var v)) return null;
        if (v.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return v.GetString();
    }

    public static string? NullableString(JsonElement obj, string name, out bool present)
    {
        present = obj.TryGetProperty(name, out var v);
        if (!present || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string or null.");
        return v.GetString();
    }

    public static int RequireInt(JsonElement obj, string name, int? min = null, int? max = null)
    {
        if (!TryGetNonNull(obj, name, out var v))
            throw new OperationException($"{name} is required and must be an integer.");
        return ReadInt(v, name, min, max);
    }

    public static int OptionalInt(JsonElement obj, string name, int fallback, int? min = null, int? max = null) =>
        OptionalIntOrNull(obj, name, min, max) ?? fallback;

    public static int? OptionalIntOrNull(JsonElement obj, string name, int? min = null, int? max = null)
    {
        if (!TryGetNonNull(obj, name, out var v)) return null;
        return ReadInt(v, name, min, max);
    }

    public static int? NullableInt(JsonElement obj, string name, out bool present, int? min = null, int? max = null)
    {
        present = obj.TryGetProperty(name, out var v);
        if (!present || v.ValueKind == JsonValueKind.Null) return null;
        return ReadInt(v, name, min, max);
    }

    private static int ReadInt(JsonElement v, string name, int? min, int? max)
    {
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int n))
            throw new OperationException($"{name} must be an integer.");
        if (min is int lo && n < lo) throw new OperationException($"{name} must be >= {lo}.");
        if (max is int hi && n > hi) throw new OperationException($"{name} must be <= {hi}.");
        return n;
    }

    public static bool RequireBool(JsonElement obj, string name)
    {
        if (!TryGetNonNull(obj, name, out var v))
            throw new OperationException($"{name} is required and must be a boolean.");
        return ReadBool(v, name);
    }

    public static bool OptionalBool(JsonElement obj, string name, bool fallback) =>
        OptionalBoolOrNull(obj, name) ?? fallback;

    public static bool? OptionalBoolOrNull(JsonElement obj, string name)
    {
        if (!TryGetNonNull(obj, name, out var v)) return null;
        return ReadBool(v, name);
    }

    private static bool ReadBool(JsonElement v, string name)
    {
        if (v.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new OperationException($"{name} must be a boolean.");
        return v.GetBoolean();
    }

    public static double OptionalNumber(JsonElement obj, string name, double fallback,
        double? min = null, double? max = null) =>
        OptionalNumberOrNull(obj, name, min, max) ?? fallback;

    public static double? OptionalNumberOrNull(JsonElement obj, string name, double? min = null, double? max = null)
    {
        if (!TryGetNonNull(obj, name, out var v)) return null;
        return ReadNumber(v, name, min, max);
    }

    public static double RequireNumber(JsonElement obj, string name, double? min = null, double? max = null)
    {
        if (!TryGetNonNull(obj, name, out var v))
            throw new OperationException($"{name} is required and must be a number.");
        return ReadNumber(v, name, min, max);
    }

    private static double ReadNumber(JsonElement v, string name, double? min, double? max)
    {
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double d) || !double.IsFinite(d))
            throw new OperationException($"{name} must be a finite number.");
        if (min is double lo && d < lo) throw new OperationException($"{name} must be >= {lo}.");
        if (max is double hi && d > hi) throw new OperationException($"{name} must be <= {hi}.");
        return d;
    }

    public static long? OptionalLong(JsonElement obj, string name)
    {
        if (!TryGetNonNull(obj, name, out var v)) return null;
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out long n))
            throw new OperationException($"{name} must be an integer.");
        return n;
    }

    public static int ParseColorValue(JsonElement value, string name)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt32(out int n) && n is >= 0 and <= 0xFFFFFF) return n;
            throw new OperationException($"{name} must be a color such as \"#RRGGBB\" or an integer 0xRRGGBB.");
        }
        if (value.ValueKind == JsonValueKind.String)
        {
            string s = value.GetString()!.Trim();
            if (s.StartsWith('#')) s = s[1..];
            if (s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, Inv, out int c) && c is >= 0 and <= 0xFFFFFF) return c;
        }
        throw new OperationException($"{name} must be a color such as \"#RRGGBB\" or an integer 0xRRGGBB.");
    }

    public static int ParseColor(JsonElement obj, string name)
    {
        if (!TryGetNonNull(obj, name, out var v))
            throw new OperationException($"{name} is required and must be a color.");
        return ParseColorValue(v, name);
    }

    public static int? OptionalColor(JsonElement obj, string name, out bool present)
    {
        present = obj.TryGetProperty(name, out var v);
        if (!present || v.ValueKind == JsonValueKind.Null) return null;
        return ParseColorValue(v, name);
    }

    public static Rational ParseFps(JsonElement obj, string name)
    {
        if (!TryGetNonNull(obj, name, out var v))
            throw new OperationException($"{name} is required.");
        Rational r;
        if (v.ValueKind == JsonValueKind.Object)
        {
            RejectUnknown(v, "num", "den");
            long num, den;
            if (!v.TryGetProperty("num", out var nv) || nv.ValueKind != JsonValueKind.Number || !nv.TryGetInt64(out num))
                throw new OperationException($"{name}.num must be an integer.");
            if (!v.TryGetProperty("den", out var dv) || dv.ValueKind != JsonValueKind.Number || !dv.TryGetInt64(out den))
                throw new OperationException($"{name}.den must be an integer.");
            if (num <= 0 || den <= 0)
                throw new OperationException($"{name} must have a positive numerator and denominator.");
            r = new Rational(num, den);
        }
        else if (v.ValueKind == JsonValueKind.String)
        {
            if (!Rational.TryParse(v.GetString(), out r) || !r.IsValid)
                throw new OperationException($"{name} must be a frame rate such as \"30000/1001\" or 30.");
        }
        else if (v.ValueKind == JsonValueKind.Number)
        {
            if (v.TryGetInt64(out long n) && n > 0) r = new Rational(n, 1);
            else if (v.TryGetDouble(out double d) && double.IsFinite(d) && d > 0 && Math.Abs(d - Math.Round(d)) < 1e-9)
                r = new Rational((long)Math.Round(d), 1);
            else
                throw new OperationException($"{name} must be an integer or rational frame rate.");
        }
        else
        {
            throw new OperationException($"{name} must be an integer, string or {{num,den}} object.");
        }
        if (!r.IsValid || r.Value <= 0 || r.Value > 300)
            throw new OperationException($"{name} must be greater than 0 and at most 300 fps.");
        return r;
    }

    public static TEnum ParseEnum<TEnum>(JsonElement obj, string name) where TEnum : struct, Enum
    {
        if (!TryGetNonNull(obj, name, out var v))
            throw new OperationException($"{name} is required and must be a string.");
        if (v.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string.");
        return ParseEnumValue<TEnum>(v.GetString()!, name);
    }

    public static TEnum? OptionalEnum<TEnum>(JsonElement obj, string name, out bool present) where TEnum : struct, Enum
    {
        present = obj.TryGetProperty(name, out var v);
        if (!present || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String)
            throw new OperationException($"{name} must be a string or null.");
        return ParseEnumValue<TEnum>(v.GetString()!, name);
    }

    public static TEnum ParseEnumValue<TEnum>(string value, string name) where TEnum : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<TEnum>())
            if (string.Equals(EnumName(candidate), value, StringComparison.OrdinalIgnoreCase))
                return candidate;
        string allowed = string.Join(", ", Enum.GetValues<TEnum>().Select(EnumName));
        throw new OperationException($"{name} must be one of: {allowed}.");
    }

    public static string EnumName<TEnum>(TEnum value) where TEnum : struct, Enum =>
        JsonNamingPolicy.CamelCase.ConvertName(value.ToString()!);

    public static string FormatColor(int value) => $"#{value & 0xFFFFFF:X6}";

    public static string NormalizeNewlines(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');
}
