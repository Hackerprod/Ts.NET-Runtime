using System.Globalization;
using System.Numerics;

namespace TypeSharp.VM.Interpreter;

// Text for Array::sort only. Do not use CLR's decimal spelling as a round-trip oracle.
internal static class DefaultSortNumberKey
{
    private const ulong FractionMask = (1UL << 52) - 1;
    private const ulong SignMask = 1UL << 63;

    internal static string Format(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "Infinity";
        if (double.IsNegativeInfinity(value)) return "-Infinity";
        if (value == 0) return "0";

        // An Int32 magnitude is exact and its round-trip interval admits no shorter
        // decimal than its integer spelling (trailing zeros are only layout).
        if (value >= int.MinValue && value <= int.MaxValue && value == Math.Truncate(value))
            return ((int)value).ToString(CultureInfo.InvariantCulture);

        ulong raw = BitConverter.DoubleToUInt64Bits(value);
        ulong magnitude = raw & ~SignMask;
        var previous = Decode(magnitude - 1);
        var current = Decode(magnitude);
        // Decoding the successor of max finite as a dyadic gives virtual 2^1024.
        var next = Decode(magnitude + 1);
        int scale = Math.Min(previous.Exponent, Math.Min(current.Exponent, next.Exponent));
        BigInteger center = Scale(current, scale);
        BigInteger lower = Scale(previous, scale) + center;
        BigInteger upper = Scale(next, scale) + center;
        center <<= 1;
        scale--; // midpoints and center now share this binary unit
        BigInteger denominator = BigInteger.One;
        if (scale < 0)
            denominator <<= -scale;
        else
        {
            lower <<= scale;
            center <<= scale;
            upper <<= scale;
        }

        // A binary significand with an even low bit includes both midpoint ties.
        bool closed = (magnitude & 1) == 0;
        int estimate = Math.Clamp((int)Math.Floor(Math.Log10(Math.Abs(value))), -324, 308);
        int first = DecimalOrder(lower, denominator, estimate);
        int last = DecimalOrder(upper, denominator, first);
        // For positive binary64, U/L <= 3. The interval thus visits at most two decades.
        var lowGrid = CreateGrid(lower, center, upper, denominator, first);
        bool negative = (raw & SignMask) != 0;
        if (last == first)
        {
            // A single decade needs no cross-grid distance products. Bound the
            // widest numerator (initial upper * 10^16) and grid point
            // (denominator * (10^17 - 1)) before choosing compact arithmetic.
            const ulong widestScale = 10_000_000_000_000_000UL;
            const ulong largestDigits = 99_999_999_999_999_999UL;
            if (lowGrid.Upper <= (BigInteger)(UInt128.MaxValue / widestScale) &&
                lowGrid.Denominator <= (BigInteger)(UInt128.MaxValue / largestDigits))
                return Search(lowGrid.Compact(), default, first, first, closed, negative);
        }
        var highGrid = last == first ? default : CreateGrid(lower, center, upper, denominator, last);
        return Search(lowGrid, highGrid, first, last, closed, negative);
    }

    private static string Search<T>(DecimalGrid<T> lowGrid, DecimalGrid<T> highGrid,
        int first, int last, bool closed, bool negative) where T : IBinaryInteger<T>
    {
        long minimum = 1;
        T ten = T.CreateChecked(10);
        for (int width = 1; width <= 17; width++)
        {
            long maximum = minimum * 10 - 1;
            var low = lowGrid.Closest(minimum, maximum, closed);
            if (last != first)
            {
                var high = highGrid.Closest(minimum, maximum, closed);
                // Grid units differ by 10; denominators need not be equal.
                if (high.Digits != 0 &&
                    (low.Digits == 0 || Prefer(high.Digits, high.Distance * lowGrid.Denominator * ten,
                                                low.Digits, low.Distance * highGrid.Denominator)))
                    return Layout(high.Digits, last - width + 1, negative);
            }
            if (low.Digits != 0)
                return Layout(low.Digits, first - width + 1, negative);

            if (width == 17) break;
            minimum *= 10;
            lowGrid.Refine(ten);
            if (last != first)
                highGrid.Refine(ten);
        }
        throw new InvalidOperationException("No round-trip decimal found for an array sort number");
    }

    private static (ulong Mantissa, int Exponent) Decode(ulong bits)
    {
        int biased = (int)(bits >> 52);
        ulong fraction = bits & FractionMask;
        return biased == 0 ? (fraction, -1074) : (fraction | (1UL << 52), biased - 1075);
    }

    private static BigInteger Scale((ulong Mantissa, int Exponent) number, int scale) =>
        (BigInteger)number.Mantissa << (number.Exponent - scale);

    private static int DecimalOrder(BigInteger numerator, BigInteger denominator, int estimate)
    {
        while (ComparePower(numerator, denominator, estimate) < 0)
            estimate--;
        while (estimate < 308 && ComparePower(numerator, denominator, estimate + 1) >= 0)
            estimate++;
        return estimate;
    }

    private static int ComparePower(BigInteger numerator, BigInteger denominator, int power) =>
        power < 0
            ? (numerator * PowersOfTen.Values[-power]).CompareTo(denominator)
            : numerator.CompareTo(denominator * PowersOfTen.Values[power]);

    private static bool Prefer<T>(long digits, T distance, long otherDigits, T otherDistance)
        where T : IBinaryInteger<T>
    {
        int comparison = distance.CompareTo(otherDistance);
        return comparison < 0 || (comparison == 0 && (digits & 1) == 0 && (otherDigits & 1) != 0);
    }

    private static DecimalGrid<BigInteger> CreateGrid(BigInteger lower, BigInteger center, BigInteger upper,
        BigInteger denominator, int decade)
    {
        if (decade < 0)
        {
            var multiplier = PowersOfTen.Values[-decade];
            return new(lower * multiplier, center * multiplier, upper * multiplier, denominator);
        }
        return new(lower, center, upper, denominator * PowersOfTen.Values[decade]);
    }

    private struct DecimalGrid<T>(T lower, T center, T upper, T denominator) where T : IBinaryInteger<T>
    {
        private T _lower = lower, _center = center, _upper = upper;
        internal readonly T Denominator = denominator;
        internal readonly T Upper => _upper;

        internal readonly DecimalGrid<UInt128> Compact() =>
            new(UInt128.CreateChecked(_lower), UInt128.CreateChecked(_center),
                UInt128.CreateChecked(_upper), UInt128.CreateChecked(Denominator));

        // The allowed k-digit integer grid is convex and ordered. Only the
        // nearest legal integer on either side of the exact center can win.
        internal readonly (long Digits, T Distance) Closest(long minimum, long maximum, bool closed)
        {
            var (floor, remainder) = T.DivRem(_center, Denominator);
            // The center is below the next decade for a compact grid: floor + 1
            // never exceeds 10^17. The wider two-decade path uses BigInteger.
            var min = T.CreateChecked(minimum);
            var max = T.CreateChecked(maximum);
            long lo = Clamp(floor, min, max);
            long hi = remainder == T.Zero ? lo : Clamp(floor + T.One, min, max);
            var left = Admit(lo, closed);
            if (hi == lo)
                return left;
            var right = Admit(hi, closed);
            return right.Digits != 0 &&
                (left.Digits == 0 || Prefer(right.Digits, right.Distance, left.Digits, left.Distance))
                ? right : left;
        }

        private readonly (long Digits, T Distance) Admit(long digits, bool closed)
        {
            T point = Denominator * T.CreateChecked(digits);
            if (closed ? point < _lower || point > _upper : point <= _lower || point >= _upper)
                return (0, T.Zero);
            return (digits, point < _center ? _center - point : point - _center);
        }

        private static long Clamp(T digits, T minimum, T maximum) =>
            long.CreateChecked(digits < minimum ? minimum : digits > maximum ? maximum : digits);

        // Going from width k to k+1 decreases the decimal step by one decade.
        internal void Refine(T ten)
        {
            _lower *= ten;
            _center *= ten;
            _upper *= ten;
        }
    }

    private static string Layout(long significand, int exponent, bool negative)
    {
        string digits = significand.ToString(CultureInfo.InvariantCulture);
        int point = digits.Length + exponent;
        string text;
        if (digits.Length <= point && point <= 21)
            text = digits + new string('0', point - digits.Length);
        else if (point > 0 && point <= 21)
            text = digits.Insert(point, ".");
        else if (point > -6 && point <= 0)
            text = "0." + new string('0', -point) + digits;
        else
        {
            int scientificExponent = point - 1;
            text = (digits.Length == 1 ? digits : digits.Insert(1, ".")) +
                (scientificExponent < 0 ? "e" : "e+") + scientificExponent.ToString(CultureInfo.InvariantCulture);
        }

        return negative ? "-" + text : text;
    }

    // Fixed, privately owned powers; later decimal-width refinement multiplies by 10.
    private static class PowersOfTen
    {
        internal static readonly BigInteger[] Values = Build();

        private static BigInteger[] Build()
        {
            var powers = new BigInteger[325];
            powers[0] = BigInteger.One;
            for (int i = 1; i < powers.Length; i++)
                powers[i] = powers[i - 1] * 10;
            return powers;
        }
    }
}
