using System.Numerics;
using System.Text;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// RT-114: sizes no quota is needed for. Each refusal is a script RangeError.
internal static class EngineCeilings
{
    internal const int MaxStringLength = 0x3FFFFFDF; // the longest CLR string

    internal const long MaxBigIntBits = 1L << 30;

    // A refused allocation of at least this many elements is a RangeError; a smaller one stays an
    // OutOfMemoryException, because then the process is short of memory whatever the script asked for.
    private const int GiantElements = 1 << 20;

    internal static TsThrownException StringTooLong() => Builtins.ScriptRangeError("Invalid string length");

    internal static TsThrownException BigIntTooLarge() => Builtins.ScriptRangeError("Maximum BigInt size exceeded");

    internal static TsThrownException ArrayTooLong() => Builtins.ScriptRangeError("Invalid array length");

    // Asked in long arithmetic before the text exists.
    internal static int StringLength(long length) =>
        length <= MaxStringLength ? (int)length : throw StringTooLong();

    internal static string Concat(string left, string right)
    {
        StringLength((long)left.Length + right.Length);
        return string.Concat(left, right);
    }

    internal static StringBuilder Append(StringBuilder target, string piece)
    {
        StringLength((long)target.Length + piece.Length);
        return target.Append(piece);
    }

    // For one allocation with nothing half built behind it.
    internal static T[] NewArray<T>(int length)
    {
        try { return new T[length]; }
        catch (OutOfMemoryException) when (length >= GiantElements) { throw AllocationFailed(); }
    }

    internal static TsThrownException AllocationFailed() => Builtins.ScriptRangeError("Array buffer allocation failed");

    // `value << count` or `value >> count` of two BigInts; a negative count shifts the other way.
    internal static BigInteger Shift(BigInteger value, BigInteger count, bool left)
    {
        if (value.IsZero || count.IsZero) return value;
        if (count.Sign < 0)
        {
            left = !left;
            count = BigInteger.Negate(count);
        }
        long bits = value.GetBitLength();
        if (!left)
        {
            if (count > bits) return value.Sign < 0 ? BigInteger.MinusOne : BigInteger.Zero;
            return value >> (int)count;
        }
        if (count > MaxBigIntBits - bits) throw BigIntTooLarge();
        return value << (int)count;
    }
}
