using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

public sealed partial class Interpreter
{
    private enum ArrayRelativeKind { At, CopyWithin }

    private static ArrayRelativeKind? ResolveArrayRelative(string operand, bool direct) => (operand, direct) switch
    {
        ("Array::<relative-at>", true) or ("at", false) => ArrayRelativeKind.At,
        ("Array::<relative-copyWithin>", true) or ("copyWithin", false) => ArrayRelativeKind.CopyWithin,
        _ => null
    };

    private TsValue InvokeArrayRelative(ArrayRelativeKind operation, TsValue[] args, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        if (args.Length == 0 || args[0] is not TsArrayValue receiver)
            throw Builtins.ArrayScriptError("TypeError", "Array relative method requires a native Array receiver");

        var array = receiver.Value;
        array.ChargeGrowthTo(context.Heap); // copyWithin may extend a shortened array
        int length = array.Count;
        double first = AbsolutePosition(ArrayCopyArg(args, 1));
        if (operation == ArrayRelativeKind.At)
            return first >= 0 && first < length ? array.Get((int)first) : TsValue.Void;

        int to = Clamp(first);
        int from = Clamp(AbsolutePosition(ArrayCopyArg(args, 2)));
        var end = ArrayCopyArg(args, 3);
        int final = end is TsVoid ? length : Clamp(AbsolutePosition(end));
        int remaining = Math.Min(final - from, length - to);
        if (remaining <= 0)
            return receiver;

        int step = 1;
        if (from < to && to < from + remaining)
        {
            step = -1;
            from += remaining - 1;
            to += remaining - 1;
        }

        int visited = 0;
        long limit = context.Limits.MaximumInstructions;
        for (; remaining > 0; --remaining, from += step, to += step)
        {
            if ((visited++ & 255) == 0)
                context.CheckCancellation();
            long used = context.InstructionCount;
            if (used >= limit)
                throw new InvalidOperationException("Execution limit exceeded");
            context.InstructionCount = used + 1;

            // Bounds are fixed, but coercion may have changed the live slots.
            // Copy a present undefined; delete, without extending, for a hole.
            if (array.IsHole(from))
                array.DeleteAt(to);
            else
                array.Set(to, array.Get(from));
        }
        return receiver;

        int Clamp(double position) => (int)Math.Clamp(position, 0, length);

        double AbsolutePosition(TsValue value)
        {
            context.CheckCancellation();
            var primitive = NumberPrimitive(value, false, module, context, caller, 0);
            // Truncate a represented Decimal before widening can round across an index.
            double position = primitive is TsDecimalValue precise
                ? (double)decimal.Truncate(precise.Value)
                : Math.Truncate(Builtins.ConvertMathPrimitive(primitive));
            context.CheckCancellation();
            if (double.IsNaN(position) || position == 0)
                return 0;
            return position < 0 ? length + position : position;
        }
    }
}
