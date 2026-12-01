using System.Numerics;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativeBigInt
{
    internal static readonly TsFunctionValue Root = new("BigInt");
    private static readonly TsFunctionValue AsIntN = new("BigInt::asIntN");
    private static readonly TsFunctionValue AsUintN = new("BigInt::asUintN");

    internal static TsFunctionValue? Read(TsValue receiver, string key) =>
        !ReferenceEquals(receiver, Root) ? null : key switch
        {
            "asIntN" => AsIntN,
            "asUintN" => AsUintN,
            _ => null,
        };

    internal static bool IsReference(TsValue value) =>
        ReferenceEquals(value, Root) || ReferenceEquals(value, AsIntN) || ReferenceEquals(value, AsUintN);
    internal static bool IsSigned(TsValue value) => ReferenceEquals(value, AsIntN);
}

public sealed partial class Interpreter
{
    private TsValue InvokeBigInt(TsValue method, ReadOnlySpan<TsValue> args, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        var first = OrdinaryBigIntPrimitive(args.IsEmpty ? TsValue.Void : args[0]);
        if (ReferenceEquals(method, NativeBigInt.Root))
            return Builtins.ToBigInt(first);

        // ToIndex finishes (or throws) before even reading the second operand's hooks.
        double number = Builtins.ConvertMathPrimitive(first);
        double index = double.IsNaN(number) ? 0 : Math.Truncate(number);
        if (index < 0 || index > 9007199254740991d)
            throw Builtins.BigIntError("RangeError", "BigInt width is outside the valid index range");

        var primitive = OrdinaryBigIntPrimitive(args.Length < 2 ? TsValue.Void : args[1]);
        if (primitive is not (TsBigIntValue or TsBoolValue or TsStringValue))
            throw Builtins.BigIntError("TypeError", "Cannot convert value to BigInt");
        var value = (TsBigIntValue)Builtins.ToBigInt(primitive);
        return NarrowBigInt(value, (long)index, NativeBigInt.IsSigned(method), context);

        TsValue OrdinaryBigIntPrimitive(TsValue operand) => operand switch
        {
            TsObjectValue obj => BigIntObjectPrimitive(obj, false, module, context, caller),
            TsArrayValue => TsValue.FromString(new NumberJoin(this, module, context, caller, 0, bigInt: true).Text(operand)),
            _ => operand,
        };
    }

    private TsValue BigIntObjectPrimitive(TsObjectValue receiver, bool stringHint,
        BytecodeModule module, ExecutionContext context, CallFrame caller)
    {
        for (int i = 0; i < 2; i++)
        {
            context.CheckCancellation();
            context.IncrementInstruction();
            bool text = (i == 0) == stringHint;
            if (!receiver.Value.Fields.TryGetValue(text ? "toString" : "valueOf", out var own))
            {
                if (text) return TsValue.FromString("[object Object]");
                continue; // default valueOf returns the receiver
            }

            if (own is not TsFunctionValue method || method.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal))
                continue;
            var result = InvokeCallable(method, [], module, context, caller, receiver);
            if (IsMathPrimitive(result))
                return result;
        }
        throw Builtins.BigIntError("TypeError", "Cannot convert object to primitive value");
    }

    private static void CheckBigIntSpace(ExecutionContext context, long needed)
    {
        long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
        long used = context.Heap.LogicalBytes;
        if (used > limit || context.PendingBigIntBytes > limit - used ||
            needed > limit - used - context.PendingBigIntBytes)
            throw new InvalidOperationException("Memory limit exceeded while coercing BigInt argument");
    }

    private static TsBigIntValue NarrowBigInt(TsBigIntValue input, long width, bool signed, ExecutionContext context)
    {
        context.CheckCancellation();
        context.IncrementInstruction();
        if (width == 0 || input.Value.IsZero)
            return width == 0 && !input.Value.IsZero ? BigIntZero : input;

        BigInteger value = input.Value;
        long bits = value.GetBitLength(); // excludes the sign, including for negative powers of two
        if (signed ? bits < width : value.Sign >= 0 && bits <= width)
            return input;

        // All no-allocation fast paths above work across the full ToIndex range.
        // Only a result that needs wrapping reaches the CLR shift and size limits.
        if (width > int.MaxValue - 32)
            throw new InvalidOperationException("Memory limit exceeded while materializing BigInt width");
        long outputBytes = 64 + 4 * (width / 32 + 2);
        long inputBytes = 64 + 4 * (bits / 32 + 2);
        long scratch = 6 * outputBytes + 4 * inputBytes;
        CheckBigIntSpace(context, scratch);
        long work = scratch / 4;
        if (context.InstructionCount > context.Limits.MaximumInstructions ||
            work > context.Limits.MaximumInstructions - context.InstructionCount)
            throw new InvalidOperationException("Execution limit exceeded while materializing BigInt width");
        context.InstructionCount += work;
        context.PendingBigIntBytes += scratch;
        try
        {
            var modulus = BigInteger.One << (int)width;
            var residue = value & (modulus - BigInteger.One);
            if (signed && residue.GetBitLength() >= width)
                residue -= modulus;
            context.CheckCancellation();
            if (residue.IsZero) return BigIntZero;
            var result = new TsBigIntValue(residue);
            context.Heap.AccountBigIntBytes(64 + 4 * (residue.GetBitLength() / 32 + 2));
            return result;
        }
        finally
        {
            context.PendingBigIntBytes -= scratch;
        }
    }

    private static readonly TsBigIntValue BigIntZero = new(BigInteger.Zero);
}
