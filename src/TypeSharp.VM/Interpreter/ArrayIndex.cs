using System.Globalization;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

/// <summary>
/// RT-45: JavaScript array-index conversion for `a[key]` reads and writes. Distinct from the
/// saturating numeric helpers used by builtin arguments (`at`, `slice`, `fromIndex`), where
/// NaN -> 0 and truncation are the right rule. Here a key is an index only when it is an
/// integral, finite number (or its canonical decimal string) in [0, MaxIndex].
/// </summary>
internal static class JsArrayIndex
{
    /// <summary>Largest supported element index (int-capped storage; JS allows up to 2^32 - 2).</summary>
    internal const int MaxIndex = int.MaxValue - 1;

    /// <summary>A write may leave at most this many holes beyond the current length.</summary>
    internal const int MaxWriteGap = 1 << 22;

    internal static bool TryGet(TsValue key, out int index)
    {
        index = 0;
        switch (key)
        {
            case TsInt32Value i:
                index = i.Value;
                return i.Value >= 0;
            case TsInt64Value l:
                return FromInt64(l.Value, out index);
            case TsUInt64Value u:
                if (u.Value > MaxIndex) return false;
                index = (int)u.Value;
                return true;
            case TsBigIntValue b:
                if (b.Value < 0 || b.Value > MaxIndex) return false;
                index = (int)b.Value;
                return true;
            case TsFloat64Value f:
                return FromDouble(f.Value, out index);
            case TsFloat32Value f32:
                return FromDouble(f32.Value, out index);
            case TsDecimalValue d:
                if (d.Value < 0 || d.Value > MaxIndex || decimal.Truncate(d.Value) != d.Value) return false;
                index = (int)d.Value;
                return true;
            case TsStringValue s:
                return FromCanonicalString(s.Value, out index);
            default:
                return false;
        }
    }

    private static bool FromInt64(long value, out int index)
    {
        index = 0;
        if (value < 0 || value > MaxIndex) return false;
        index = (int)value;
        return true;
    }

    private static bool FromDouble(double value, out int index)
    {
        index = 0;
        // -0 passes (-0 >= 0) and becomes 0; NaN fails every comparison.
        if (!(value >= 0 && value <= MaxIndex) || Math.Floor(value) != value) return false;
        index = (int)value;
        return true;
    }

    private static bool FromCanonicalString(string key, out int index)
    {
        index = 0;
        if (key.Length == 0 || (key.Length > 1 && key[0] == '0')) return false;
        foreach (char c in key)
        {
            int digit = c - '0';
            if ((uint)digit > 9 || index > (MaxIndex - digit) / 10) { index = 0; return false; }
            index = index * 10 + digit;
        }
        return true;
    }

    /// <summary>Read `array[key]`: element, or member lookup for other string keys, else undefined.</summary>
    internal static TsValue Read(TsArray array, TsValue key, Func<string, TsValue> member)
    {
        if (TryGet(key, out int index)) return array.Get(index);
        return key is TsStringValue name ? member(name.Value) : TsValue.Void;
    }

    /// <summary>Write `array[key] = value`: only real indexes are writable; the rest throw a TypeError.</summary>
    internal static void Write(TsArray array, TsValue key, TsValue value)
    {
        if (!TryGet(key, out int index))
            throw Builtins.ArrayScriptError("TypeError",
                $"Cannot set non-index property '{Describe(key)}' on an array");
        if (index >= array.Count && (long)index - array.Count > MaxWriteGap)
            throw Builtins.ArrayScriptError("RangeError", "Invalid array length");
        array.Set(index, value);
    }

    private static string Describe(TsValue key) => key switch
    {
        TsStringValue s => s.Value,
        TsFloat64Value f => f.Value.ToString("R", CultureInfo.InvariantCulture),
        TsFloat32Value f => f.Value.ToString("R", CultureInfo.InvariantCulture),
        TsInt32Value i => i.Value.ToString(CultureInfo.InvariantCulture),
        TsInt64Value l => l.Value.ToString(CultureInfo.InvariantCulture),
        TsBoolValue b => b.Value ? "true" : "false",
        TsNull => "null",
        TsVoid => "undefined",
        _ => key.ValueType.ToString()
    };
}
