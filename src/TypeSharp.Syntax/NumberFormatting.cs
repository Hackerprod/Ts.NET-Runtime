using System.Globalization;

namespace TypeSharp.Syntax;

/// <summary>
/// Culture-invariant ECMAScript Number::toString. Lives in the lowest shared project
/// so the lexer/binder/IR/VM/interop all use one formatter.
/// </summary>
public static class NumberFormatting
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string ToJsString(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "Infinity";
        if (double.IsNegativeInfinity(value)) return "-Infinity";
        if (value == 0) return "0"; // also -0
        if (Math.Abs(value) < 9_007_199_254_740_992d && value == Math.Truncate(value))
            return ((long)value).ToString(Invariant);
        Span<char> raw = stackalloc char[32];
        value.TryFormat(raw, out int n, "R", Invariant);
        return Layout(raw[..n]);
    }

    /// <summary>Shortest round-trip digits of the float itself (0.3f -> "0.3").</summary>
    public static string ToJsString(float value)
    {
        if (float.IsNaN(value)) return "NaN";
        if (float.IsPositiveInfinity(value)) return "Infinity";
        if (float.IsNegativeInfinity(value)) return "-Infinity";
        if (value == 0) return "0";
        if (Math.Abs(value) < 16_777_216f && value == MathF.Truncate(value))
            return ((int)value).ToString(Invariant);
        Span<char> raw = stackalloc char[32];
        value.TryFormat(raw, out int n, "R", Invariant);
        return Layout(raw[..n]);
    }

    // raw: .NET "R" text of a finite non-zero value, e.g. "-1.5E-07", "123.45", "1E+21".
    private static string Layout(ReadOnlySpan<char> raw)
    {
        bool negative = raw[0] == '-';
        if (negative) raw = raw[1..];
        int e = raw.IndexOf('E');
        int scale = 0;
        if (e >= 0)
        {
            scale = int.Parse(raw[(e + 1)..], NumberStyles.AllowLeadingSign, Invariant);
            raw = raw[..e];
        }
        Span<char> digits = stackalloc char[raw.Length];
        int count = 0, point = -1;
        foreach (char c in raw)
        {
            if (c == '.') point = count;
            else digits[count++] = c;
        }
        if (point < 0) point = count;
        int n = point + scale; // value = 0.d1d2... * 10^n after leading zeros removed
        int lead = 0;
        while (lead < count - 1 && digits[lead] == '0') lead++;
        n -= lead;
        var d = digits[lead..count];
        while (d.Length > 1 && d[^1] == '0') d = d[..^1];
        int k = d.Length;

        var sb = new System.Text.StringBuilder(32);
        if (negative) sb.Append('-');
        if (k <= n && n <= 21)
        {
            sb.Append(d).Append('0', n - k);
        }
        else if (0 < n && n <= 21)
        {
            sb.Append(d[..n]).Append('.').Append(d[n..]);
        }
        else if (-6 < n && n <= 0)
        {
            sb.Append("0.").Append('0', -n).Append(d);
        }
        else
        {
            sb.Append(d[0]);
            if (k > 1) sb.Append('.').Append(d[1..]);
            int exp = n - 1;
            sb.Append('e').Append(exp < 0 ? '-' : '+').Append(Math.Abs(exp).ToString(Invariant));
        }
        return sb.ToString();
    }
}
