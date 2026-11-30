using System.Globalization;
using System.Numerics;
using TypeSharp.VM.Interpreter;
using ExecutionContext = TypeSharp.VM.Interpreter.ExecutionContext;

namespace TypeSharp.VM.Memory;

/// <summary>Numeric, array-like, and integer-indexed rules specific to Uint8Array.</summary>
internal static class Uint8ArrayOperations
{
    private const double MaxArrayLikeLength = 9_007_199_254_740_991d;
    private const string SetRangeMessage = "Offset or source length is outside the destination Uint8Array bounds";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly BigInteger MaxFixedIntegerKey = BigInteger.Pow(10, 21);

    // Supplied only by the active VM for its represented typed byte operations.
    // Contextless callers never gain script callback dispatch.
    internal delegate TsValue InvokeOwnMethod(TsFunctionValue method, TsValue receiver);
    internal delegate TsValue ReadSourceProperty(TsObjectValue source, string key);
    internal delegate bool TryResumeSource(TsGeneratorValue source, out TsValue value);
    internal delegate bool TryMapHook(TsObjectValue source, bool text, out TsValue value);

    internal delegate bool TryNominalPrimitive(TsObjectValue source, bool text, out TsValue value, Action? step = null);

    internal sealed record Conversion(ExecutionContext Context, InvokeOwnMethod Own, TryNominalPrimitive Nominal);

    internal static bool IsPrimitive(TsValue value) =>
        value is TsVoid or TsNull or TsBoolValue or TsBigIntValue or TsStringValue || TryPrimitiveNumber(value, out _);

    internal static TsUint8ArrayValue Range(TsUint8ArrayValue receiver, TsValue[] args, bool view, Conversion? invoke = null)
    {
        int start = args.Length > 1 ? RelativeIndex(args[1], receiver.Length, invoke) : 0;
        int end = args.Length > 2 && args[2] is not TsVoid ? RelativeIndex(args[2], receiver.Length, invoke) : receiver.Length;
        end = Math.Max(start, end);
        return view ? receiver.Subarray(start, end) : receiver.Slice(start, end);
    }

    internal static TsValue At(TsUint8ArrayValue receiver, TsValue value, Conversion? invoke = null)
    {
        double index = StrictRelativeIndex(value, receiver.Length, invoke);
        return index >= 0 && index < receiver.Length
            ? TsValue.FromInt32(receiver.Get((int)index))
            : TsValue.Void;
    }

    internal static int Search(TsUint8ArrayValue receiver, TsValue[] args, bool reverse, Conversion? invoke = null)
    {
        int length = receiver.Length;
        if (length == 0) return -1;

        // For lastIndexOf, omitted starts at the tail while explicit undefined is zero.
        double start = args.Length > 2 ? StrictRelativeIndex(args[2], length, invoke) : reverse ? length - 1 : 0;
        if (reverse)
        {
            if (start < 0) return -1;
            start = Math.Min(start, length - 1);
        }
        else
        {
            if (start >= length) return -1;
            start = Math.Max(start, 0);
        }

        // Do not use ToNumber/ToUint8 on a needle. Equality is numeric and exact.
        if (!TryPrimitiveNumber(args[1], out double needle) || !(needle >= 0 && needle <= byte.MaxValue) ||
            needle != Math.Truncate(needle))
            return -1;
        byte match = (byte)needle;
        int step = reverse ? -1 : 1;
        for (int index = (int)start; index >= 0 && index < length; index += step)
            if (receiver.Get(index) == match) return index;
        return -1;
    }

    internal static TsUint8ArrayValue Fill(TsUint8ArrayValue receiver, TsValue[] args, Conversion? invoke = null)
    {
        byte value = ToUint8(args[1], invoke);
        int length = receiver.Length;
        int start = OptionalRangeIndex(args, 2, length, 0, invoke);
        int end = OptionalRangeIndex(args, 3, length, length, invoke);
        if (end > start) receiver.FillBytes(start, end - start, value);
        return receiver;
    }

    internal static TsUint8ArrayValue CopyWithin(TsUint8ArrayValue receiver, TsValue[] args, Conversion? invoke = null)
    {
        int length = receiver.Length;
        int target = RelativeIndex(args[1], length, invoke);
        int start = RelativeIndex(args[2], length, invoke);
        int end = OptionalRangeIndex(args, 3, length, length, invoke);
        int count = Math.Min(end - start, length - target);
        if (count > 0) receiver.CopyWithin(target, start, count);
        return receiver;
    }

    internal static TsUint8ArrayValue With(TsUint8ArrayValue receiver, TsValue[] args, Conversion? invoke = null)
    {
        double index = StrictRelativeIndex(args[1], receiver.Length, invoke);
        byte value = ToUint8(args[2], invoke);
        if (index < 0 || index >= receiver.Length)
            throw ScriptError("RangeError", "Index is outside the Uint8Array bounds");
        var bytes = receiver.CopyBytes();
        bytes[(int)index] = value;
        return new TsUint8ArrayValue(bytes);
    }

    private static double StrictRelativeIndex(TsValue value, int length, Conversion? invoke)
    {
        double index = ToIntegerOrInfinity(value, invoke);
        return index < 0 ? length + index : index;
    }

    private static int OptionalRangeIndex(TsValue[] args, int slot, int length, int fallback, Conversion? invoke) =>
        args.Length > slot && args[slot] is not TsVoid ? RelativeIndex(args[slot], length, invoke) : fallback;

    internal static TsValue Set(TsUint8ArrayValue target, TsValue[] args, Conversion? invoke = null, ReadSourceProperty? read = null)
    {
        double offset = args.Length > 2 ? ToIntegerOrInfinity(args[2], invoke) : 0;
        if (offset < 0)
            throw ScriptError("RangeError", SetRangeMessage);
        if (args.Length < 2 || args[1] is TsNull or TsVoid)
            throw ScriptError("TypeError", "Uint8Array.set requires a non-null source");

        var source = args[1];
        double length = ArrayLikeLength(source, invoke, read);
        if (offset > target.Length || length > target.Length - offset)
            throw ScriptError("RangeError", SetRangeMessage);

        int start = (int)offset;
        if (source is TsUint8ArrayValue typed)
        {
            typed.CopyTo(target, start);
        }
        else
        {
            // Capacity was checked before coercing any source elements. A later
            // TypeError does not roll back successfully converted earlier bytes.
            for (int i = 0; i < (int)length; i++)
                target.SetByte(start + i, ToUint8(ArrayLikeAt(source, i, read), invoke));
        }
        return TsValue.Void;
    }

    internal static TsUint8ArrayValue ConstructActive(TsValue[] args, ExecutionContext ctx, Conversion invoke,
        ReadSourceProperty read, TryResumeSource resume, TryMapHook mapHook)
    {
        var source = args.Length == 0 ? TsValue.Void : args[0];
        if (source is not (TsArrayValue or TsSetValue or TsMapValue or TsGeneratorValue or TsObjectValue) ||
            source is TsGeneratorValue { Frame.Function.IsAsync: true })
            return Construct(args, invoke);

        using var work = new SourceWork(ctx);
        if (source is TsObjectValue)
        {
            // Array-like objects retain ordered live reads (no snapshot).
            double length = ArrayLikeLength(source, invoke, read);
            var bytes = work.Destination(CheckedLength(length));
            for (int i = 0; i < bytes.Length; i++)
            {
                work.Step();
                bytes[i] = ToUint8(ArrayLikeAt(source, i, read), invoke);
            }
            return new TsUint8ArrayValue(bytes);
        }

        if (source is TsMapValue map)
        {
            var pairs = new SourceBuffer<KeyValuePair<TsValue, TsValue>>(work, map.Value.Count, 2 * IntPtr.Size);
            foreach (var pair in map.Value.Entries)
            {
                work.Step();
                pairs.Add(pair);
            }
            var bytes = work.Destination(pairs.Count);
            var join = new SourceBuffer<JoinFrame>(work, 0, IntPtr.Size + 2 * sizeof(int));
            Action stepSlot = work.Step;
            for (int i = 0; i < bytes.Length; i++)
            {
                // The pair comma fixes the byte at zero, but each child is
                // still converted, in order and with its precise throw boundary.
                var pair = pairs[i];
                ValidateMapText(pair.Key, work, join, invoke, mapHook, stepSlot);
                ValidateMapText(pair.Value, work, join, invoke, mapHook, stepSlot);
            }
            return new TsUint8ArrayValue(bytes);
        }

        int known = source switch
        {
            TsArrayValue array => array.Value.Count,
            TsSetValue set => set.Value.Count,
            _ => 0
        };
        var refs = new SourceBuffer<TsValue>(work, known, IntPtr.Size);
        if (source is TsGeneratorValue generator)
        {
            while (true)
            {
                work.Step();
                ctx.CheckRecursionDepth();
                ctx.CheckMemory();
                bool more = resume(generator, out var value);
                work.Check();
                if (!more) break;
                refs.Add(value);
            }
        }
        else
        {
            for (int i = 0; i < known; i++)
            {
                work.Step();
                refs.Add(source is TsArrayValue a ? a.Value.Get(i) : ((TsSetValue)source).Value.GetAt(i));
            }
        }

        var destination = work.Destination(refs.Count);
        for (int i = 0; i < refs.Count; i++)
        {
            work.Step();
            destination[i] = ToUint8(refs[i], invoke);
        }
        return new TsUint8ArrayValue(destination);
    }

    private readonly record struct JoinFrame(TsArray Array, int Length, int Next);

    private static void ValidateMapText(TsValue value, SourceWork work, SourceBuffer<JoinFrame> path, Conversion conversion, TryMapHook hook, Action stepSlot)
    {
        while (true)
        {
            work.Step();
            if (value is TsArrayValue array)
            {
                bool recursive = false;
                for (int p = path.Count - 1; p >= 0; --p)
                {
                    work.Step();
                    if (ReferenceEquals(path[p].Array, array.Value)) { recursive = true; break; }
                }
                if (!recursive)
                    path.Add(new JoinFrame(array.Value, array.Value.Count, 0));
            }
            else if (value is TsObjectValue obj)
            {
                bool primitive = conversion.Nominal(obj, true, out _, stepSlot);
                for (int phase = 0; phase < 2 && !primitive; ++phase)
                {
                    work.Step();
                    if (hook(obj, phase == 0, out var result))
                    {
                        work.Check();
                        primitive = IsPrimitive(result);
                    }
                }
                if (!primitive) throw ScriptError("TypeError", "Cannot convert object to primitive value");
            }

            while (path.Count != 0 && path[path.Count - 1].Next == path[path.Count - 1].Length)
            {
                work.Step();
                path.Pop();
            }
            if (path.Count == 0) return;

            int last = path.Count - 1;
            var frame = path[last];
            path[last] = frame with { Next = frame.Next + 1 };
            value = frame.Array.Get(frame.Next);
        }
    }

    internal static void CheckIngestionAllowance(ExecutionContext ctx, long reserve = 0)
    {
        ctx.CheckCancellation();
        long ceiling = Math.Min(ctx.Heap.MaxBytes, ctx.Limits.MaximumMemoryBytes);
        long heap = ctx.Heap.LogicalBytes;
        if (ceiling < 0 || heap > ceiling || ctx.PendingUint8ArrayBytes > ceiling - heap ||
            reserve > ceiling - heap - ctx.PendingUint8ArrayBytes)
            throw new InvalidOperationException("Memory limit exceeded: Uint8Array ingestion scratch");
    }

    // Charges reserved arrays, including both sides of a resize and a byte
    // destination while nested calls are running. Only this operation's delta
    // is released by Dispose, including a partially acquired snapshot.
    private sealed class SourceWork(ExecutionContext ctx) : IDisposable
    {
        internal const int ArrayOverhead = 32;
        private long _owned;

        internal void Check(long reserve = 0)
        {
            CheckIngestionAllowance(ctx, reserve);
        }

        internal void Step()
        {
            ctx.IncrementInstruction();
            Check();
        }

        internal void Reserve(long bytes)
        {
            Check(bytes);
            _owned += bytes;
            ctx.PendingUint8ArrayBytes += bytes;
        }

        internal void Release(long bytes)
        {
            _owned -= bytes;
            ctx.PendingUint8ArrayBytes -= bytes;
        }

        internal byte[] Destination(int count)
        {
            Reserve(count + (long)ArrayOverhead);
            return new byte[count];
        }

        public void Dispose() => Release(_owned);
    }

    private sealed class SourceBuffer<T>
    {
        private readonly SourceWork _work;
        private readonly int _stride;
        private T[] _items = [];
        internal int Count { get; private set; }
        internal T this[int i] { get => _items[i]; set => _items[i] = value; }

        internal SourceBuffer(SourceWork work, int count, int stride)
        {
            _work = work;
            _stride = stride;
            if (count != 0) Grow(CheckedLength(count));
        }

        private long Bytes(int capacity) => SourceWork.ArrayOverhead + (long)capacity * _stride;

        private void Grow(int capacity)
        {
            _work.Reserve(Bytes(capacity));
            var previous = _items;
            var next = new T[capacity];
            Array.Copy(previous, next, Count);
            _items = next;
            if (previous.Length != 0) _work.Release(Bytes(previous.Length));
        }

        internal void Add(T value)
        {
            if (Count == _items.Length)
            {
                _ = CheckedLength((long)Count + 1);
                Grow((int)Math.Min(Array.MaxLength, Math.Max(4, (long)Count * 2)));
            }
            _items[Count++] = value;
        }

        internal void Pop() => _items[--Count] = default!;
    }

    internal static TsUint8ArrayValue Construct(TsValue[] args, Conversion? invoke = null)
    {
        var source = args.Length == 0 ? TsValue.Void : args[0];
        if (source is TsUint8ArrayValue typed)
            return new TsUint8ArrayValue(typed.CopyBytes());

        if (source is TsSetValue set)
        {
            var bytes = Allocate(set.Value.Count);
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = ToUint8(set.Value.GetAt(i), invoke);
            return new TsUint8ArrayValue(bytes);
        }

        if (source is TsMapValue map)
        {
            var bytes = Allocate(map.Value.Count);
            foreach (var entry in map.Value.Entries)
            {
                // A native Map entry converts as [key, value]. Its comma guarantees
                // NaN, but the two default string conversions can throw in order.
                _ = JoinPrimitive(entry.Key);
                _ = JoinPrimitive(entry.Value);
            }
            return new TsUint8ArrayValue(bytes);
        }

        if (source is TsArrayValue or TsObjectValue)
        {
            var bytes = Allocate(ArrayLikeLength(source, invoke));
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = ToUint8(ArrayLikeAt(source, i), invoke);
            return new TsUint8ArrayValue(bytes);
        }

        return new TsUint8ArrayValue(Allocate(ToIntegerOrInfinity(source, invoke)));
    }

    internal static TsValue ReadElement(TsUint8ArrayValue target, TsValue index, Conversion? invoke = null)
    {
        var key = ClassifyKey(index, target.Length, invoke, out int element);
        return key switch
        {
            KeyKind.Element => TsValue.FromFloat64(target.Get(element)),
            KeyKind.Length => TsValue.FromFloat64(target.Length),
            _ => TsValue.Void
        };
    }

    internal static void WriteElement(TsUint8ArrayValue target, TsValue index, TsValue value, Conversion? invoke = null)
    {
        var key = ClassifyKey(index, target.Length, invoke, out int element);
        if (key is KeyKind.Element or KeyKind.CanonicalInvalid)
        {
            // The RHS conversion precedes the bounds check for a canonical
            // numeric property key, even if no backing element can be written.
            byte converted = ToUint8(value, invoke);
            if (key == KeyKind.Element)
                target.SetByte(element, converted);
        }
    }

    internal static byte ToUint8(TsValue value) => ToUint8(value, null);

    private static byte ToUint8(TsValue value, Conversion? invoke)
    {
        double number = ToNumber(value, invoke);
        if (!double.IsFinite(number) || number == 0)
            return 0;

        double remainder = Math.Truncate(number) % 256;
        return (byte)(remainder < 0 ? remainder + 256 : remainder);
    }

    private static byte[] Allocate(double length) => new byte[CheckedLength(length)];

    private static int CheckedLength(double length)
    {
        if (length < 0 || length > Array.MaxLength)
            throw ScriptError("RangeError", "Invalid Uint8Array length");
        return (int)length;
    }

    private static double ArrayLikeLength(TsValue source, Conversion? invoke, ReadSourceProperty? read = null) => source switch
    {
        TsUint8ArrayValue typed => typed.Length,
        TsArrayValue array => array.Value.Count,
        TsStringValue text => text.Value.Length,
        TsObjectValue obj => Math.Clamp(ToIntegerOrInfinity(read is null ? OwnField(obj.Value, "length") : read(obj, "length"), invoke), 0, MaxArrayLikeLength),
        _ => 0
    };

    private static TsValue ArrayLikeAt(TsValue source, int index, ReadSourceProperty? read = null) => source switch
    {
        TsArrayValue array => array.Value.Get(index),
        TsStringValue text => TsValue.FromString(text.Value[index].ToString()),
        TsObjectValue obj => read is null ? OwnField(obj.Value, index.ToString(Invariant)) : read(obj, index.ToString(Invariant)),
        _ => TsValue.Void
    };

    private static TsValue OwnField(TsObject obj, string name) =>
        obj.Fields.TryGetValue(name, out var value) ? value : TsValue.Void;

    private static int RelativeIndex(TsValue value, int length, Conversion? invoke)
    {
        double index = ToIntegerOrInfinity(value, invoke);
        if (index >= length) return length;
        if (index <= -length) return 0;
        return index < 0 ? length + (int)index : (int)index;
    }

    private static double ToIntegerOrInfinity(TsValue value, Conversion? invoke)
    {
        double number = ToNumber(value, invoke);
        return double.IsNaN(number) ? 0 : Math.Truncate(number);
    }

    private static bool TryPrimitiveNumber(TsValue? value, out double number)
    {
        switch (value)
        {
            case TsInt32Value n: number = n.Value; return true;
            case TsInt64Value n: number = n.Value; return true;
            case TsUInt64Value n: number = n.Value; return true;
            case TsFloat32Value n: number = n.Value; return true;
            case TsFloat64Value n: number = n.Value; return true;
            case TsDecimalValue n: number = (double)n.Value; return true;
            default: number = double.NaN; return false;
        }
    }

    private static double ToNumber(TsValue value, Conversion? invoke)
    {
        value = ConvertPrimitive(value, stringHint: false, invoke);
        if (TryPrimitiveNumber(value, out double number))
            return number;

        return value switch
        {
            TsNull => 0,
            TsBoolValue flag => flag.Value ? 1 : 0,
            TsBigIntValue => throw ScriptError("TypeError", "Cannot convert a BigInt value to a number"),
            TsStringValue text => ParseNumber(text.Value),
            TsArrayValue or TsUint8ArrayValue => JoinPrimitive(value, invoke) switch
            {
                null => double.NaN,
                TsVoid => 0,
                TsStringValue text => ParseNumber(text.Value),
                // Array joining turns a BigInt into decimal text first.
                TsBigIntValue big => EcmaNumberText.BoundedIntegerToDouble(big.Value),
                var leaf when TryPrimitiveNumber(leaf, out double n) => n,
                _ => double.NaN
            },
            TsObjectValue obj when Builtins.TryGetNativeDateTimestamp(obj, out var stamp) => stamp,
            TsObjectValue obj => DefaultObjectNumber(obj),
            _ => double.NaN
        };
    }

    // Ordinary own methods only: no prototype lookup, generic conversion, or
    // recursive callback inside Array/Map/native default conversion.
    private static TsValue ConvertPrimitive(TsValue value, bool stringHint, Conversion? invoke)
    {
        if (invoke is null || value is not TsObjectValue plain)
            return value;
        if (invoke.Nominal(plain, stringHint, out var primitive))
            return primitive;
        if (plain.Value.TypeName != "Object")
            return value;

        bool HasCallable(string name) => plain.Value.Fields.TryGetValue(name, out var method) && method is TsFunctionValue;
        if (!HasCallable("valueOf") && !HasCallable("toString"))
            return value;

        TsValue? TrySlot(string name)
        {
            // Re-read actual presence when this slot is reached: the previous
            // callback may replace or remove it. Own undefined is a shadow.
            if (!plain.Value.Fields.TryGetValue(name, out var field))
                return name == "toString" ? TsValue.FromString("[object Object]") : null;
            if (field is not TsFunctionValue method)
                return null;
            var result = invoke.Own(method, value);
            return IsPrimitive(result) ? result : null;
        }

        return (stringHint
                ? TrySlot("toString") ?? TrySlot("valueOf")
                : TrySlot("valueOf") ?? TrySlot("toString"))
            ?? throw ScriptError("TypeError", "Cannot convert object to primitive value");
    }

    private static double DefaultObjectNumber(TsObjectValue obj)
    {
        ValidateObjectStringConversion(obj.Value);
        return double.NaN;
    }

    private static void ValidateObjectStringConversion(TsObject obj)
    {
        // No user callback/prototype dispatch here. A represented ordinary object
        // with a noncallable own toString has no available default string method.
        if (obj.TypeName == "Object" && obj.Fields.TryGetValue("toString", out var shadow)
            && shadow is not TsFunctionValue && OwnField(obj, "valueOf") is not TsFunctionValue)
            throw ScriptError("TypeError", "Cannot convert object to primitive value");
    }

    // For numeric/key classification only three forms are needed: empty (Void),
    // a single meaningful leaf, or text which cannot be numeric or a field (null).
    // Even in the last form all present children are visited, because a later
    // conversion can throw. Frames and the active-path set avoid CLR recursion.
    private static TsValue? JoinPrimitive(TsValue value, Conversion? conversion = null)
    {
        if (value is not TsArrayValue root)
            return JoinLeaf(value);

        if (conversion != null)
            return JoinContextual(root, conversion);

        var active = new HashSet<TsArray>(ReferenceEqualityComparer.Instance) { root.Value };
        var frames = new List<(TsArray Array, int Next)> { (root.Value, 0) };
        TsValue? result = TsValue.Void;
        while (frames.Count != 0)
        {
            var (array, next) = frames[^1];
            if (next == array.Count)
            {
                if (next == 0) result = TsValue.Void;
                if (next > 1) result = null;
                active.Remove(array);
                frames.RemoveAt(frames.Count - 1);
                continue;
            }

            frames[^1] = (array, next + 1);
            var child = array.Get(next); // Holes are undefined.
            if (child is TsArrayValue nested)
            {
                if (active.Add(nested.Value))
                    frames.Add((nested.Value, 0));
                else
                    result = TsValue.Void; // A recursive join contributes no text.
            }
            else
            {
                result = JoinLeaf(child);
            }
        }
        return result;
    }

    private static TsValue? JoinContextual(TsArrayValue root, Conversion conversion)
    {
        using var work = new SourceWork(conversion.Context);
        var frames = new SourceBuffer<JoinFrame>(work, 0, IntPtr.Size + 2 * sizeof(int));
        Action stepSlot = work.Step;
        frames.Add(new JoinFrame(root.Value, root.Value.Count, 0));
        TsValue? summary = TsValue.Void;
        while (frames.Count != 0)
        {
            work.Step();
            int last = frames.Count - 1;
            var frame = frames[last];
            if (frame.Next == frame.Length)
            {
                if (frame.Length == 0) summary = TsValue.Void;
                if (frame.Length > 1) summary = null;
                frames.Pop();
                continue;
            }

            frames[last] = frame with { Next = frame.Next + 1 };
            // Capture length once but read each remaining index at its turn.
            var child = frame.Array.Get(frame.Next);
            if (child is TsArrayValue nested)
            {
                bool cycle = false;
                for (int i = last; i >= 0; --i)
                {
                    work.Step();
                    if (ReferenceEquals(nested.Value, frames[i].Array)) { cycle = true; break; }
                }
                if (cycle) summary = TsValue.Void;
                else frames.Add(new JoinFrame(nested.Value, nested.Value.Count, 0));
            }
            else if (child is TsObjectValue obj && conversion.Nominal(obj, true, out var converted, stepSlot))
            {
                work.Check();
                // Hook results use represented ToString, not the array's
                // special rule that an original null/undefined element is empty.
                summary = converted switch
                {
                    TsVoid => TsValue.FromString("undefined"),
                    TsNull => TsValue.FromString("null"),
                    TsBoolValue b => TsValue.FromString(b.Value ? "true" : "false"),
                    // Numeric and BigInt values are equivalent summaries of
                    // their represented numeric text; no large text buffer.
                    _ => converted
                };
            }
            else summary = JoinLeaf(child);
        }
        return summary;
    }

    private static TsValue? JoinLeaf(TsValue value)
    {
        switch (value)
        {
            case TsNull or TsVoid:
                return TsValue.Void;
            case TsUint8ArrayValue { Length: 0 }:
                return TsValue.Void;
            case TsUint8ArrayValue { Length: 1 } one:
                return TsValue.FromInt32(one.Get(0));
            case TsStringValue or TsBigIntValue:
                return value;
            case TsObjectValue obj:
                ValidateObjectStringConversion(obj.Value);
                return null; // Includes native Date's nonnumeric default string form.
            default:
                return TryPrimitiveNumber(value, out _) ? value : null;
        }
    }

    private static double ParseNumber(string text) => EcmaNumberText.Parse(text);

    private enum KeyKind { Ordinary, CanonicalInvalid, Element, Length }

    private static KeyKind ClassifyKey(TsValue key, int length, Conversion? invoke, out int element)
    {
        key = ConvertPrimitive(key, stringHint: true, invoke);
        element = 0;
        TsValue? primitive = key is TsArrayValue or TsUint8ArrayValue ? JoinPrimitive(key, invoke) : key;
        if (primitive is null) return KeyKind.Ordinary;
        if (TryPrimitiveNumber(primitive, out double number))
            return ClassifyNumber(number, length, out element);

        switch (primitive)
        {
            case TsStringValue text:
                return ClassifyString(text.Value, length, out element);
            case TsBigIntValue big:
                // At 10^21 a Number string uses exponent form, which cannot
                // match the decimal property key produced by a BigInt.
                if (big.Value <= -MaxFixedIntegerKey || big.Value >= MaxFixedIntegerKey)
                    return KeyKind.Ordinary;
                return ClassifyString(big.Value.ToString(Invariant), length, out element);
            case TsObjectValue obj:
                ValidateObjectStringConversion(obj.Value);
                return KeyKind.Ordinary;
            default:
                return KeyKind.Ordinary;
        }
    }

    private static KeyKind ClassifyString(string key, int length, out int element)
    {
        element = 0;
        if (key is "length" or "byteLength") return KeyKind.Length;
        if (key is "-0") return KeyKind.CanonicalInvalid;
        // Fast path for small, canonical decimal integers. The formatting path
        // handles overlarge and fractional keys and the exact JS exponent forms.
        if (key.Length != 0 && (key[0] != '0' || key.Length == 1)
            && int.TryParse(key, NumberStyles.None, Invariant, out int index)
            && key.AsSpan().IndexOf('\0') < 0)
            return ClassifyNumber(index, length, out element);
        if (key.Length > 32) return KeyKind.Ordinary;
        double number = ParseNumber(key);
        return key == CanonicalNumberText(number)
            ? ClassifyNumber(number, length, out element) : KeyKind.Ordinary;
    }

    private static KeyKind ClassifyNumber(double number, int length, out int element)
    {
        element = 0;
        if (!(number >= 0 && number < length && number == Math.Truncate(number)))
            return KeyKind.CanonicalInvalid;
        element = (int)number;
        return KeyKind.Element;
    }

    internal static string CanonicalNumberText(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "Infinity";
        if (double.IsNegativeInfinity(value)) return "-Infinity";
        if (value == 0) return "0";

        string sign = value < 0 ? "-" : "";
        double magnitude = Math.Abs(value);
        string raw = magnitude.ToString("R", Invariant);
        int e = raw.IndexOf('E');
        int scale = e < 0 ? 0 : int.Parse(raw.AsSpan(e + 1), NumberStyles.AllowLeadingSign, Invariant);
        string significand = e < 0 ? raw : raw[..e];
        int dot = significand.IndexOf('.');
        int decimalPoint = (dot < 0 ? significand.Length : dot) + scale;
        string digits = dot < 0 ? significand : significand.Remove(dot, 1);
        int leading = 0;
        while (digits[leading] == '0') leading++;
        decimalPoint -= leading;
        digits = digits[leading..].TrimEnd('0');

        if (magnitude >= 1e-6 && magnitude < 1e21)
        {
            if (decimalPoint <= 0) return sign + "0." + new string('0', -decimalPoint) + digits;
            if (decimalPoint >= digits.Length) return sign + digits + new string('0', decimalPoint - digits.Length);
            return sign + digits.Insert(decimalPoint, ".");
        }

        int exponent = decimalPoint - 1;
        string mantissa = digits.Length == 1 ? digits : digits.Insert(1, ".");
        return sign + mantissa + "e" + (exponent >= 0 ? "+" : "") + exponent.ToString(Invariant);
    }

    internal static TsThrownException ScriptError(string name, string message)
    {
        var error = new TsObject(name);
        error.SetField("name", TsValue.FromString(name));
        error.SetField("message", TsValue.FromString(message));
        return new TsThrownException(TsValue.FromObject(error));
    }
}
