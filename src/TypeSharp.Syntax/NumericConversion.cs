namespace TypeSharp.Syntax;

/// <summary>
/// Floating-point to integer conversions with one defined behaviour on every runtime.
/// A plain C# cast of an out-of-range or NaN double is saturating on .NET 9+ but
/// platform-defined on .NET 8, so every such cast goes through these helpers:
/// NaN converts to 0 and out-of-range values clamp to the target's bounds. The
/// ECMAScript modulo-2^32 ToInt32 lives in the VM (NumericOps.JsToInt32).
/// </summary>
public static class NumericConversion
{
    public static int SaturatingToInt32(double value) =>
        value != value ? 0
        : value >= 2147483648.0 ? int.MaxValue
        : value <= -2147483648.0 ? int.MinValue
        : (int)value;

    public static int SaturatingToInt32(float value) => SaturatingToInt32((double)value);

    public static uint SaturatingToUInt32(double value) =>
        value != value ? 0u
        : value >= 4294967296.0 ? uint.MaxValue
        : value <= 0.0 ? 0u
        : (uint)value;

    public static long SaturatingToInt64(double value) =>
        value != value ? 0L
        : value >= 9223372036854775808.0 ? long.MaxValue
        : value <= -9223372036854775808.0 ? long.MinValue
        : (long)value;

    public static long SaturatingToInt64(float value) => SaturatingToInt64((double)value);

    public static ulong SaturatingToUInt64(double value) =>
        value != value ? 0UL
        : value >= 18446744073709551616.0 ? ulong.MaxValue
        : value <= 0.0 ? 0UL
        : (ulong)value;

    public static ulong SaturatingToUInt64(float value) => SaturatingToUInt64((double)value);
}
