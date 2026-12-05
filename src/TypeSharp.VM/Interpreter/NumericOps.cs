using System.Numerics;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// GC-04: JS number/bigint classification and the dynamic (`any`) numeric lane.
// number class: Int32 Int64 Float32 Float64 Decimal; bigint class: UInt64 BigInt.
internal static class NumericOps
{
    internal static bool IsBig(TsValue v) => v is TsBigIntValue or TsUInt64Value;
    internal static bool IsNumber(TsValue v) => v is TsInt32Value or TsInt64Value or TsFloat32Value or TsFloat64Value or TsDecimalValue;
    private static bool IsInt(TsValue v) => v is TsInt32Value or TsInt64Value;
    private static long L(TsValue v) => v is TsInt32Value i ? i.Value : ((TsInt64Value)v).Value;
    private static bool IsFloat(TsValue v) => v is TsFloat32Value or TsFloat64Value;

    internal static double D(TsValue v) => v switch
    {
        TsInt32Value x => x.Value, TsInt64Value x => x.Value, TsUInt64Value x => x.Value,
        TsBigIntValue x => (double)x.Value, TsFloat32Value x => x.Value, TsFloat64Value x => x.Value,
        TsDecimalValue x => (double)x.Value, TsBoolValue x => x.Value ? 1 : 0, TsStringValue s => EcmaNumberText.Parse(s.Value), _ => 0.0,
    };

    private static TsThrownException Err(string name, string msg) => Builtins.ArrayScriptError(name, msg);

    // integral value of a number-class operand as BigInteger; throws TypeError when mixing is impossible
    internal static BigInteger BigOf(TsValue v) => B(v);
    private static BigInteger B(TsValue v) => v switch
    {
        TsInt32Value x => x.Value, TsInt64Value x => x.Value, TsUInt64Value x => x.Value, TsBigIntValue x => x.Value,
        TsFloat64Value x when double.IsFinite(x.Value) && Math.Truncate(x.Value) == x.Value => new BigInteger(x.Value),
        TsFloat32Value x when float.IsFinite(x.Value) && MathF.Truncate(x.Value) == x.Value => new BigInteger(x.Value),
        TsDecimalValue x when decimal.Truncate(x.Value) == x.Value => new BigInteger(x.Value),
        _ => throw Err("TypeError", "Cannot mix BigInt and other types"),
    };

    private static TsValue BigArith(DynKind k, TsValue l, TsValue r)
    {
        var a = B(l); var b = B(r);
        switch (k)
        {
            case DynKind.Add: return TsValue.FromBigInt(a + b);
            case DynKind.Sub: return TsValue.FromBigInt(a - b);
            case DynKind.Mul: return TsValue.FromBigInt(a * b);
            case DynKind.Div: if (b.IsZero) throw Err("RangeError", "Division by zero"); return TsValue.FromBigInt(BigInteger.Divide(a, b));
            default: if (b.IsZero) throw Err("RangeError", "Division by zero"); return TsValue.FromBigInt(BigInteger.Remainder(a, b));
        }
    }

    internal enum DynKind { Add, Sub, Mul, Div, Mod }

    private static TsValue F(double d) => TsValue.FromFloat64(d);

    internal static TsValue Arith(DynKind k, TsValue l, TsValue r)
    {
        if (l is TsFloat64Value fa && r is TsFloat64Value fb) return F(Dbl(k, fa.Value, fb.Value));
        if (IsBig(l) || IsBig(r)) return BigArith(k, l, r);
        if (IsInt(l) && IsInt(r))
        {
            long x = L(l), y = L(r);
            // Int32 + Int32 is Float64 (GC-01 pin, OrdinaryPlusTests); every other integer pair is exact Int64.
            if (k == DynKind.Add && l is TsInt32Value && r is TsInt32Value) return F((double)x + y);
            switch (k)
            {
                case DynKind.Add: { long z; try { z = checked(x + y); } catch (OverflowException) { return F((double)x + y); } return TsValue.FromInt64(z); }
                case DynKind.Sub: { long z; try { z = checked(x - y); } catch (OverflowException) { return F((double)x - y); } return TsValue.FromInt64(z); }
                case DynKind.Mul: { long z; try { z = checked(x * y); } catch (OverflowException) { return F((double)x * y); } if (z == 0 && (x < 0 || y < 0)) return F(-0.0); return TsValue.FromInt64(z); }
                case DynKind.Div:
                    if (y == 0) return F(x == 0 ? double.NaN : x > 0 ? double.PositiveInfinity : double.NegativeInfinity);
                    if (y != -1 && x % y == 0 && !(x == 0 && y < 0)) return TsValue.FromInt64(x / y);
                    if (y == -1 && x != long.MinValue && x != 0) return TsValue.FromInt64(-x);
                    return F((double)x / y);
                default:
                    if (y == 0) return F(double.NaN);
                    if (y == -1) return x < 0 ? F(-0.0) : TsValue.FromInt64(0);
                    { long z = x % y; if (z == 0 && x < 0) return F(-0.0); return TsValue.FromInt64(z); }
            }
        }
        if ((l is TsDecimalValue || r is TsDecimalValue) && (IsInt(l) || l is TsDecimalValue) && (IsInt(r) || r is TsDecimalValue))
        {
            decimal x = l is TsDecimalValue dl ? dl.Value : L(l), y = r is TsDecimalValue dr ? dr.Value : L(r);
            try
            {
                switch (k)
                {
                    case DynKind.Add: return TsValue.FromDecimal(x + y);
                    case DynKind.Sub: return TsValue.FromDecimal(x - y);
                    case DynKind.Mul: return TsValue.FromDecimal(x * y);
                    case DynKind.Div: if (y != 0) return TsValue.FromDecimal(x / y); break;
                    default: if (y != 0) return TsValue.FromDecimal(x % y); break;
                }
            }
            catch (OverflowException) { }
        }
        return F(Dbl(k, D(l), D(r)));
    }

    private static double Dbl(DynKind k, double a, double b) => k switch
    {
        DynKind.Add => a + b, DynKind.Sub => a - b, DynKind.Mul => a * b, DynKind.Div => a / b, _ => a % b,
    };

    // `+` and `+=` on dynamic operands: strings concatenate, else numeric Add.
    internal static TsValue Plus(TsValue l, TsValue r)
    {
        if (l is TsStringValue || r is TsStringValue)
            return TsValue.FromString(EngineCeilings.Concat(Text(l), Text(r)));
        return Arith(DynKind.Add, l, r);
    }

    private static string Text(TsValue v) => v is TsStringValue s ? s.Value : v is TsBigIntValue or TsUInt64Value ? v.ToString()! : Builtins.FormatNumberPrimitiveText(v);

    internal static TsValue Neg(TsValue v)
    {
        switch (v)
        {
            case TsBigIntValue or TsUInt64Value: return TsValue.FromBigInt(-B(v));
            case TsInt64Value l when l.Value != 0 && l.Value != long.MinValue: return TsValue.FromInt64(-l.Value);
            case TsDecimalValue m: return TsValue.FromDecimal(-m.Value);
            default: return F(-D(v));
        }
    }

    // ++/-- step: Int32 stays Int32 while it fits (HEAD pin), Int64 exact, floats Float64.
    internal static TsValue Step(TsValue v, int delta)
    {
        switch (v)
        {
            case TsInt32Value i: { long z = (long)i.Value + delta; return z is >= int.MinValue and <= int.MaxValue ? TsValue.FromInt32((int)z) : TsValue.FromInt64(z); }
            case TsInt64Value l: { try { return TsValue.FromInt64(checked(l.Value + delta)); } catch (OverflowException) { return F((double)l.Value + delta); } }
            case TsDecimalValue m: return TsValue.FromDecimal(m.Value + delta);
            case TsBigIntValue or TsUInt64Value: return TsValue.FromBigInt(B(v) + delta);
            default: return F(D(v) + delta);
        }
    }

    // ECMAScript ToInt32: NaN/Infinity -> 0, otherwise truncate and wrap modulo 2^32.
    internal static int JsToInt32(TsValue v) => v switch
    {
        TsInt32Value i => i.Value,
        TsInt64Value l => unchecked((int)l.Value),
        _ => JsToInt32(D(v)),
    };

    internal static int JsToInt32(double d)
    {
        if (!double.IsFinite(d)) return 0;
        d = Math.Truncate(d);
        if (d >= int.MinValue && d <= int.MaxValue) return (int)d;
        double m = d % 4294967296.0;
        if (m < 0) m += 4294967296.0;
        return unchecked((int)(uint)m);
    }

    // `x as int64` on a floating number: toward zero; NaN -> 0; out of range saturates.
    internal static TsValue TruncInt64(TsValue v)
    {
        if (v is TsInt32Value or TsInt64Value) return v;
        double d = D(v);
        if (double.IsNaN(d)) return TsValue.FromInt64(0);
        d = Math.Truncate(d);
        return TsValue.FromInt64(d >= 9.2233720368547758E18 ? long.MaxValue : d <= -9.2233720368547758E18 ? long.MinValue : (long)d);
    }

    internal static TsValue Coerce(TsValue v) => v switch
    {
        TsInt32Value i => TsValue.FromBigInt(i.Value),
        TsInt64Value l => TsValue.FromBigInt(l.Value),
        _ => v,
    };

    // ----- comparison: null = unordered (NaN) -----
    internal static int? Cmp(TsValue l, TsValue r)
    {
        if (l is TsStringValue ls && r is TsStringValue rs) return Math.Sign(string.CompareOrdinal(ls.Value, rs.Value));
        bool bl = IsBig(l), br = IsBig(r);
        if (bl && br) return B(l).CompareTo(B(r));
        if (bl) return CmpBig(B(l), r);
        if (br) { var c = CmpBig(B(r), l); return c is null ? null : -c; }
        if (IsInt(l) && IsInt(r)) return L(l).CompareTo(L(r));
        if (l is TsDecimalValue || r is TsDecimalValue) return CmpDec(l, r);
        if (l is TsInt64Value ll && IsFloat(r)) return CmpLongDouble(ll.Value, D(r));
        if (r is TsInt64Value rl && IsFloat(l)) { var c = CmpLongDouble(rl.Value, D(l)); return c is null ? null : -c; }
        double a = D(l), b = D(r);
        if (double.IsNaN(a) || double.IsNaN(b)) return null;
        return a < b ? -1 : a > b ? 1 : 0;
    }

    internal static int? CmpLongDouble(long a, double b)
    {
        if (double.IsNaN(b)) return null;
        if (b >= 9223372036854775808.0) return -1;
        if (b < -9223372036854775808.0) return 1;
        double fl = Math.Floor(b); long fb = (long)fl;
        if (a < fb) return -1; if (a > fb) return 1;
        return fl == b ? 0 : -1;
    }

    private static int? CmpBig(BigInteger a, TsValue n)
    {
        switch (n)
        {
            case TsInt32Value or TsInt64Value: return a.CompareTo(new BigInteger(L(n)));
            case TsDecimalValue m:
            {
                var t = new BigInteger(decimal.Truncate(m.Value));
                int c = a.CompareTo(t);
                if (c != 0) return c;
                var frac = m.Value - decimal.Truncate(m.Value);
                return frac > 0 ? -1 : frac < 0 ? 1 : 0;
            }
            default:
            {
                double d = D(n);
                if (double.IsNaN(d)) return null;
                if (double.IsPositiveInfinity(d)) return -1;
                if (double.IsNegativeInfinity(d)) return 1;
                double fl = Math.Floor(d);
                int c = a.CompareTo(new BigInteger(fl));
                if (c != 0) return c;
                return fl == d ? 0 : -1;
            }
        }
    }

    private static int? CmpDec(TsValue l, TsValue r)
    {
        if (l is TsDecimalValue a && r is TsDecimalValue b) return a.Value.CompareTo(b.Value);
        if (l is TsDecimalValue dl)
        {
            if (IsInt(r)) return dl.Value.CompareTo((decimal)L(r));
            double d = D(r); if (double.IsNaN(d)) return null;
            if (double.IsInfinity(d)) return d > 0 ? -1 : 1;
            if (Math.Truncate(d) == d && decimal.Truncate(dl.Value) == dl.Value) return new BigInteger(dl.Value).CompareTo(new BigInteger(d));
            double x = (double)dl.Value; return x < d ? -1 : x > d ? 1 : 0;
        }
        var c = CmpDec(r, l); return c is null ? null : -c;
    }

    internal static bool Eq(TsValue l, TsValue r) => Cmp(l, r) == 0;
    internal static bool Lt(TsValue l, TsValue r) => Cmp(l, r) is < 0;
    internal static bool Le(TsValue l, TsValue r) => Cmp(l, r) is <= 0;
    internal static bool Gt(TsValue l, TsValue r) => Cmp(l, r) is > 0;
    internal static bool Ge(TsValue l, TsValue r) => Cmp(l, r) is >= 0;
}
