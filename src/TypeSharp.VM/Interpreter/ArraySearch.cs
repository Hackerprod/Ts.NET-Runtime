using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

public sealed partial class Interpreter
{
    private enum ArraySearchKind { Includes, IndexOf, LastIndexOf }

    private static ArraySearchKind? ResolveArraySearch(string operand, bool direct) => (operand, direct) switch
    {
        ("Array::includes", true) or ("includes", false) => ArraySearchKind.Includes,
        ("Array::indexOf", true) or ("indexOf", false) => ArraySearchKind.IndexOf,
        ("Array::lastIndexOf", true) or ("lastIndexOf", false) => ArraySearchKind.LastIndexOf,
        _ => null
    };

    private TsValue InvokeArraySearch(TsArray array, ArraySearchKind operation, TsValue[] args, BytecodeModule module,
        ExecutionContext context, CallFrame caller)
    {
        bool includes = operation == ArraySearchKind.Includes;
        bool reverse = operation == ArraySearchKind.LastIndexOf;
        int length = array.Count; // Capture before the offset may enter script.
        if (length == 0)
            return Result(-1);

        double start = reverse ? length - 1 : 0;
        if (args.Length > 2)
        {
            context.CheckCancellation();
            var primitive = NumberPrimitive(args[2], false, module, context, caller, 0);
            // Truncate a represented Decimal before rounding it to a Double.
            double relative = primitive is TsDecimalValue precise
                ? (double)decimal.Truncate(precise.Value)
                : Math.Truncate(Builtins.ConvertMathPrimitive(primitive));
            context.CheckCancellation();
            if (double.IsNaN(relative))
                relative = 0;
            start = relative < 0 ? length + relative : relative;
            if (reverse)
                start = Math.Min(start, length - 1);
            else
                start = Math.Max(start, 0);
        }
        if (start < 0 || start >= length)
            return Result(-1);

        TsValue needle = args.Length > 1 ? args[1] : TsValue.Void;
        int step = reverse ? -1 : 1;
        long limit = context.Limits.MaximumInstructions;
        int visited = 0;
        for (int index = (int)start; index >= 0 && index < length; index += step)
        {
            if ((visited++ & 255) == 0)
                context.CheckCancellation();
            long used = context.InstructionCount;
            if (used >= limit)
                throw new InvalidOperationException("Execution limit exceeded");
            context.InstructionCount = used + 1;

            // Bounds stay fixed, but the offset hook may have changed the live slots.
            // Includes reads through missing slots; the strict searches skip them.
            if (!includes && array.IsHole(index))
                continue;
            TsValue item = array.Get(index);
            if (includes ? Builtins.SameValueZero(item, needle) : StrictEquals(item, needle))
                return Result(index);
        }
        return Result(-1);

        TsValue Result(int index) => includes ? TsValue.FromBool(index >= 0) : TsValue.FromInt32(index);
    }
}
