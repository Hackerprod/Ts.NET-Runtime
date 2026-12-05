using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

public sealed partial class Interpreter
{
    private enum ArrayCopyKind { Sort, Splice, With }

    private static ArrayCopyKind? ResolveArrayCopyOperand(string operand) => operand switch
    {
        "Array::<copy-toSorted>" => ArrayCopyKind.Sort,
        "Array::<copy-toSpliced>" => ArrayCopyKind.Splice,
        "Array::<copy-with>" => ArrayCopyKind.With,
        _ => null
    };

    private static ArrayCopyKind? ResolveBareArrayCopy(string operand) => operand switch
    {
        "toSorted" => ArrayCopyKind.Sort,
        "toSpliced" => ArrayCopyKind.Splice,
        "with" => ArrayCopyKind.With,
        _ => null
    };

    private TsValue InvokeArrayCopy(ArrayCopyKind operation, TsValue[] args, BytecodeModule module,
        ExecutionContext context, CallFrame frame)
    {
        if (args.Length == 0 || args[0] is not TsArrayValue array)
            throw Builtins.ArrayScriptError("TypeError", "Array copy method requires a native Array receiver");

        int length = array.Value.Count;
        return operation switch
        {
            ArrayCopyKind.Sort => CopySorted(array.Value, length, ArrayCopyArg(args, 1), module, context, frame),
            ArrayCopyKind.Splice => CopySpliced(array.Value, length, args),
            ArrayCopyKind.With => CopyWith(array.Value, length, args),
            _ => throw new InvalidOperationException("Unknown native Array copy operation")
        };
    }

    private static TsValue ArrayCopyArg(TsValue[] args, int index) =>
        index < args.Length ? args[index] : TsValue.Void;

    // Deliberately no object-to-primitive dispatch and no BigInt-to-Number conversion.
    private static double ArrayCopyNumber(TsValue value) => value switch
    {
        TsInt32Value number => number.Value,
        TsFloat32Value number => number.Value,
        TsFloat64Value number => number.Value,
        TsDecimalValue number => (double)number.Value,
        TsBoolValue flag => flag.Value ? 1 : 0,
        TsNull => 0,
        TsVoid => double.NaN,
        TsStringValue text => EcmaNumberText.Parse(text.Value),
        _ => throw Builtins.ArrayScriptError("TypeError", "Array copy requires a primitive Number-compatible operand")
    };

    private static double ArrayCopyPosition(TsValue value)
    {
        // Truncate Decimal before widening; widening first can round across a valid index.
        if (value is TsDecimalValue precise)
            return (double)decimal.Truncate(precise.Value);
        double number = ArrayCopyNumber(value);
        return double.IsNaN(number) || number == 0 ? 0 : Math.Truncate(number);
    }

    private static TsValue CopySpliced(TsArray source, int length, TsValue[] args)
    {
        double relative = ArrayCopyPosition(ArrayCopyArg(args, 1));
        int start = (int)Math.Clamp(relative < 0 ? length + relative : relative, 0, length);
        int skip = args.Length switch
        {
            1 => 0,
            2 => length - start,
            _ => (int)Math.Clamp(ArrayCopyPosition(args[2]), 0, length - start)
        };
        long resultLength = (long)length - skip + Math.Max(0, args.Length - 3);
        if (resultLength > Array.MaxLength)
            throw Builtins.ArrayScriptError("RangeError", "Array copy length exceeds the supported range");

        var result = new TsArray((int)resultLength);
        for (int i = 0; i < start; i++)
        {
            ExecutionContext.Poll(i);
            result.Add(source.Get(i));
        }
        for (int i = 3; i < args.Length; i++)
            result.Add(args[i]);
        for (int i = start + skip; i < length; i++)
        {
            ExecutionContext.Poll(i - start - skip);
            result.Add(source.Get(i));
        }
        return new TsArrayValue(result);
    }

    private static TsValue CopyWith(TsArray source, int length, TsValue[] args)
    {
        double relative = ArrayCopyPosition(ArrayCopyArg(args, 1));
        double absolute = relative < 0 ? length + relative : relative;
        if (absolute < 0 || absolute >= length)
            throw Builtins.ArrayScriptError("RangeError", "Array copy index is outside the array");

        int index = (int)absolute;
        var result = new TsArray(length);
        for (int i = 0; i < length; i++)
        {
            ExecutionContext.Poll(i);
            result.Add(i == index ? ArrayCopyArg(args, 2) : source.Get(i));
        }
        return new TsArrayValue(result);
    }

    private readonly record struct ArrayCopySortEntry(TsValue Value, string? Key = null);

    private TsValue CopySorted(TsArray source, int length, TsValue compare,
        BytecodeModule module, ExecutionContext context, CallFrame frame)
    {
        if (compare is not (TsVoid or TsFunctionValue))
            throw Builtins.ArrayScriptError("TypeError", "Array sort comparator is not callable");

        // Read through holes and save all entries before entering any user code.
        var defined = new List<ArrayCopySortEntry>();
        var undefined = new List<TsValue>();
        for (int i = 0; i < length; i++)
        {
            ExecutionContext.Poll(i);
            var value = source.Get(i);
            if (value is TsVoid)
                undefined.Add(value);
            else
                defined.Add(new(value));
        }

        var entries = defined.ToArray();
        if (entries.Length > 1)
        {
            if (compare is TsFunctionValue callback)
            {
                StableArrayCopySort(entries, (left, right) =>
                {
                    if (callback.FunctionName.EndsWith("::.ctor", StringComparison.Ordinal))
                        throw Builtins.ArrayScriptError("TypeError", "Class constructor cannot be invoked without new");
                    double number = ArrayCopyNumber(InvokeCallable(callback, [left.Value, right.Value], module, context, frame));
                    // NaN and either zero are ties; never truncate a fractional sign.
                    return number < 0 ? -1 : number > 0 ? 1 : 0;
                });
            }
            else
            {
                for (int i = 0; i < entries.Length; i++)
                {
                    var value = entries[i].Value;
                    if (value is not (TsStringValue or TsBoolValue or TsNull or TsInt32Value or TsInt64Value
                        or TsUInt64Value or TsBigIntValue or TsFloat32Value or TsFloat64Value or TsDecimalValue))
                        throw Builtins.ArrayScriptError("TypeError", "Default Array copy sort cannot convert objects");
                    entries[i] = new(value, DefaultPrimitiveSortKey(value));
                }
                StableArrayCopySort(entries, static (left, right) => string.CompareOrdinal(left.Key, right.Key));
            }
        }

        var result = new TsArray(length);
        foreach (var entry in entries)
            result.Add(entry.Value);
        foreach (var value in undefined)
            result.Add(value);
        return new TsArrayValue(result);
    }

    // Merge left on ties. Calling the comparator directly preserves VM throws;
    // the CLR sorting APIs wrap exceptions thrown by user comparators.
    private static void StableArrayCopySort(ArrayCopySortEntry[] entries, Comparison<ArrayCopySortEntry> compare)
    {
        var buffer = new ArrayCopySortEntry[entries.Length];
        Sort(0, entries.Length);

        void Sort(int first, int end)
        {
            if (end - first < 2)
                return;
            int middle = first + (end - first) / 2;
            Sort(first, middle);
            Sort(middle, end);
            int left = first, right = middle;
            for (int i = first; i < end; i++)
                buffer[i] = right == end || (left < middle && compare(entries[left], entries[right]) <= 0)
                    ? entries[left++] : entries[right++];
            Array.Copy(buffer, first, entries, first, end - first);
        }
    }
}
