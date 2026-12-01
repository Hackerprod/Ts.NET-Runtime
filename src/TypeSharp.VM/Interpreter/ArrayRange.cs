using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

public sealed partial class Interpreter
{
    private enum ArrayRangeKind { Slice, Splice, Fill }

    private static ArrayRangeKind? ResolveArrayRange(string operand, bool direct) => (operand, direct) switch
    {
        ("Array::slice", true) or ("slice", false) => ArrayRangeKind.Slice,
        ("Array::splice", true) or ("splice", false) => ArrayRangeKind.Splice,
        ("Array::fill", true) or ("fill", false) => ArrayRangeKind.Fill,
        _ => null
    };

    private TsValue InvokeArrayRange(TsArrayValue receiver, ArrayRangeKind kind, TsValue[] args,
        BytecodeModule module, ExecutionContext context, CallFrame caller)
    {
        var array = receiver.Value;
        int length = array.Count; // Hooks can change the live slots, but not these bounds.
        context.CheckCancellation();

        var startValue = ArrayCopyArg(args, kind == ArrayRangeKind.Fill ? 2 : 1);
        int start = startValue is TsVoid ? 0 : Relative(startValue);
        if (kind != ArrayRangeKind.Splice)
        {
            var endValue = ArrayCopyArg(args, kind == ArrayRangeKind.Fill ? 3 : 2);
            int end = endValue is TsVoid ? length : Relative(endValue);
            if (kind == ArrayRangeKind.Slice)
                return array.CopyArrayRange(start, Math.Max(end - start, 0), context);

            var value = ArrayCopyArg(args, 1);
            for (int i = start; i < end; i++)
                array.SetArrayRangeSlot(i, value, context);
            return receiver;
        }

        int remaining = length - start;
        int remove = args.Length == 1 ? 0 : args.Length == 2 ? remaining
            : (int)Math.Clamp(Integer(args[2]), 0, remaining);
        int insert = Math.Max(args.Length - 3, 0);
        int finalLength = TsArray.CheckRangeLength(checked((long)length - remove + insert));
        var removed = array.CopyArrayRange(start, remove, context);

        int shiftEnd = length - remove;
        if (insert < remove)
        {
            for (int i = start; i < shiftEnd; i++)
                array.MoveArrayRangeSlot(i + remove, i + insert, context);
            for (int i = length - 1; i >= finalLength; i--)
                array.DeleteArrayRangeSlot(i, context);
        }
        else if (insert > remove)
        {
            for (int i = shiftEnd - 1; i >= start; i--)
                array.MoveArrayRangeSlot(i + remove, i + insert, context);
        }

        for (int i = 0; i < insert; i++)
            array.SetArrayRangeSlot(start + i, args[i + 3], context);
        array.AssignArrayRangeLength(finalLength, context);
        return removed;

        int Relative(TsValue value)
        {
            double position = Integer(value);
            return (int)Math.Clamp(position < 0 ? length + position : position, 0, length);
        }

        double Integer(TsValue value)
        {
            context.CheckCancellation();
            var primitive = NumberPrimitive(value, false, module, context, caller, 0);
            context.CheckCancellation();
            // Decimal must truncate before double rounding can cross an integer.
            double integer = primitive is TsDecimalValue precise
                ? (double)decimal.Truncate(precise.Value)
                : Math.Truncate(Builtins.ConvertMathPrimitive(primitive));
            return double.IsNaN(integer) || integer == 0 ? 0 : integer;
        }
    }
}
