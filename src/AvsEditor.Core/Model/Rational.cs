using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AvsEditor.Core.Model;

/// <summary>An exact frame rate (e.g. 30000/1001). Serialized as "num/den".</summary>
[JsonConverter(typeof(RationalJsonConverter))]
public readonly record struct Rational
{
    public Rational(long num, long den)
    {
        if (den == 0) throw new ArgumentException("Denominator must be non-zero.", nameof(den));
        if (den < 0) { num = -num; den = -den; }
        long g = Gcd(Math.Abs(num), den);
        Num = g == 0 ? num : num / g;
        Den = g == 0 ? den : den / g;
    }

    public long Num { get; }
    public long Den { get; }
    public double Value => (double)Num / Den;
    public bool IsValid => Num > 0 && Den > 0;

    public static Rational Fps30 => new(30, 1);

    /// <summary>Parses "30000/1001", "30" or "29.97".</summary>
    public static bool TryParse(string? s, out Rational r)
    {
        r = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        s = s.Trim();
        int slash = s.IndexOf('/');
        if (slash >= 0)
        {
            if (long.TryParse(s[..slash], NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) &&
                long.TryParse(s[(slash + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out long d) && d != 0)
            {
                r = new Rational(n, d);
                return true;
            }
            return false;
        }
        if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long whole))
        {
            r = new Rational(whole, 1);
            return true;
        }
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double f) && f > 0)
        {
            r = FromDouble(f);
            return true;
        }
        return false;
    }

    /// <summary>Recognizes NTSC-style rates (x000/1001) and falls back to 1/1000 precision.</summary>
    public static Rational FromDouble(double fps)
    {
        foreach (int baseRate in new[] { 24, 30, 48, 60, 120 })
        {
            if (Math.Abs(fps - baseRate * 1000.0 / 1001) < 0.005) return new Rational(baseRate * 1000, 1001);
        }
        if (Math.Abs(fps - Math.Round(fps)) < 0.0005) return new Rational((long)Math.Round(fps), 1);
        return new Rational((long)Math.Round(fps * 1000), 1000);
    }

    /// <summary>Number of whole frames at this rate covering <paramref name="seconds"/> (rounded).</summary>
    public int FramesFor(double seconds) => (int)Math.Round(seconds * Num / Den);

    public double SecondsFor(long frames) => (double)frames * Den / Num;

    public override string ToString() =>
        Den == 1 ? Num.ToString(CultureInfo.InvariantCulture) : $"{Num}/{Den}";

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}

internal sealed class RationalJsonConverter : JsonConverter<Rational>
{
    public override Rational Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? s = reader.TokenType == JsonTokenType.Number
            ? reader.GetDouble().ToString(CultureInfo.InvariantCulture)
            : reader.GetString();
        if (s is null or "" or "0/0") return default; // unknown (images, VFR)
        return Rational.TryParse(s, out var r) ? r : throw new JsonException($"Invalid frame rate '{s}'.");
    }

    public override void Write(Utf8JsonWriter writer, Rational value, JsonSerializerOptions options) =>
        writer.WriteStringValue($"{value.Num}/{value.Den}");
}
