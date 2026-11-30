using System.Numerics;
using TypeSharp.IR;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static partial class NativeDate
{
    private static readonly TsFunctionValue NowReference = new(DateStaticOperand.Now);
    private static readonly TsFunctionValue ParseReference = new(DateStaticOperand.Parse);
    private static readonly TsFunctionValue UtcReference = new(DateStaticOperand.Utc);

    internal static TsFunctionValue? GetStaticReference(string operand) => operand switch
    {
        DateStaticOperand.Now => NowReference,
        DateStaticOperand.Parse => ParseReference,
        DateStaticOperand.Utc => UtcReference,
        _ => null,
    };

    internal static bool IsStaticReference(TsValue value) =>
        ReferenceEquals(value, NowReference) || ReferenceEquals(value, ParseReference) || ReferenceEquals(value, UtcReference);

    internal static TsValue InvokeStatic(TsFunctionValue function, ExecutionContext context,
        ReadOnlySpan<TsValue> args, InvokeOwnMethod invoke)
    {
        Charge(context, 1);
        if (ReferenceEquals(function, NowReference))
            return TsValue.FromFloat64(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        if (ReferenceEquals(function, ParseReference))
            return TsValue.FromFloat64(ParseStaticArgument(context, args.IsEmpty ? TsValue.Void : args[0], invoke));
        if (ReferenceEquals(function, UtcReference))
            return TsValue.FromFloat64(MakeStaticUtc(context, args, invoke));
        throw new InvalidOperationException("Unknown native Date static reference");
    }

    private static double MakeStaticUtc(ExecutionContext context, ReadOnlySpan<TsValue> args, InvokeOwnMethod invoke)
    {
        if (args.IsEmpty) return double.NaN;
        Span<double> values = stackalloc double[7];
        values.Clear();
        values[2] = 1;
        bool invalid = false;
        for (int i = 0; i < Math.Min(values.Length, args.Length); i++)
        {
            double n = ConvertArgument(context, args[i], component: true, invoke);
            invalid |= !double.IsFinite(n);
            values[i] = Math.Truncate(n);
        }
        if (invalid) return double.NaN;

        double year = values[0];
        if (year is >= 0 and <= 99) year += 1900;
        var yearOffset = FloorDiv(new BigInteger(values[1]), 12, out int month);
        double balancedYear = year + RoundIntegerToEven(yearOffset);
        // All months of the boundary years are valid civil seeds. Clip only
        // the final timestamp, after rolling over the date and time parts.
        if (balancedYear is < -271821 or > 275760) return double.NaN;
        double first = (int)DaysFromCivil(new BigInteger(balancedYear), month + 1);
        double day = (first + values[2]) - 1d;
        return TimeClip(MakeDate(day, MakeSetterTime(values[3], values[4], values[5], values[6])));
    }

    private static double ParseStaticArgument(ExecutionContext context, TsValue value, InvokeOwnMethod invoke)
    {
        if (value is TsArrayValue or TsUint8ArrayValue)
            return DateJoin.Convert(context, value, component: false, invoke, staticParse: true);
        if (value is TsObjectValue receiver && IsConversionObject(receiver))
        {
            var primitive = ConvertObject(context, receiver, stringHint: true, invoke);
            if (primitive == null)
            {
                // Default Date display only exposes the whole second; use
                // floor for pre-epoch values. Actual own hooks ran first.
                return TryGetTimestamp(receiver, out var stamp) ? Math.Floor(stamp / 1000d) * 1000d : double.NaN;
            }
            value = primitive;
        }

        if (value is TsStringValue text)
            return ParseStaticText(context, text.Value);
        return IsPrimitive(value) ? DateJoin.ParseScalar(context, value, invoke) : double.NaN;
    }

    private static double ParseStaticText(ExecutionContext context, ReadOnlySpan<char> text)
    {
        // Separate strict parser: constructor-only fallback and UTC-without-
        // offset semantics must not leak into this entry point.
        Charge(context, text.Length);
        if (text.IsEmpty || text.Length > 32) return double.NaN;
        int at = 0, month = 1, day = 1, hour = 0, minute = 0, second = 0, ms = 0;
        bool negative = Take(text, ref at, '-');
        bool expanded = negative || Take(text, ref at, '+');
        if (!ReadDigits(text, ref at, expanded ? 6 : 4, out int year) || (negative && year == 0))
            return double.NaN;
        if (negative) year = -year;
        if (Take(text, ref at, '-'))
        {
            if (!ReadDigits(text, ref at, 2, out month) || month is < 1 or > 12) return double.NaN;
            if (Take(text, ref at, '-') &&
                (!ReadDigits(text, ref at, 2, out day) || day is < 1 or > 31)) return double.NaN;
        }

        bool local = false;
        int offset = 0;
        if (Take(text, ref at, 'T'))
        {
            if (!ReadDigits(text, ref at, 2, out hour) || !Take(text, ref at, ':') ||
                !ReadDigits(text, ref at, 2, out minute)) return double.NaN;
            if (Take(text, ref at, ':'))
            {
                if (!ReadDigits(text, ref at, 2, out second)) return double.NaN;
                if (Take(text, ref at, '.') && !ReadDigits(text, ref at, 3, out ms)) return double.NaN;
            }
            if (hour > 24 || minute > 59 || second > 59 ||
                (hour == 24 && (minute != 0 || second != 0 || ms != 0))) return double.NaN;
            if (at == text.Length)
            {
                local = true;
            }
            else if (!Take(text, ref at, 'Z'))
            {
                int sign = Take(text, ref at, '+') ? 1 : Take(text, ref at, '-') ? -1 : 0;
                if (sign == 0 || !ReadDigits(text, ref at, 2, out int hours) || !Take(text, ref at, ':') ||
                    !ReadDigits(text, ref at, 2, out int minutes) || hours > 23 || minutes > 59) return double.NaN;
                offset = sign * (hours * 60 + minutes);
            }
        }
        if (at != text.Length) return double.NaN;

        // Normalize calendar rollover before local transition selection. Apply
        // explicit offsets before clipping, including at the two range edges.
        long days = (long)DaysFromCivil(year, month) + day - 1;
        long civil = days * DayMilliseconds + ((hour * 60L + minute - offset) * 60 + second) * 1000 + ms;
        return local ? ParseLocalCivil(context, civil) : TimeClip(civil);
    }

    private static double ParseLocalCivil(ExecutionContext context, long civil)
    {
        var zone = TimeZoneInfo.Local;
        return zone.HasSameRules(TimeZoneInfo.Utc) ? TimeClip(civil)
            : TimeClip(DateLocalTime.Resolve(zone, civil, () => Charge(context, 1)));
    }
}
