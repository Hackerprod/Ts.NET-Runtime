using System.Globalization;
using System.Text;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativeString
{
    private const string Prefix = "String::";
    internal const string ConstructBox = TypeSharp.IR.StringValueOperand.ConstructBox;
    internal const string IsBox = TypeSharp.IR.StringValueOperand.IsBox;
    private static readonly TsFunctionValue ValueOf = new("String::valueOf");
    private static readonly TsFunctionValue ToStringMethod = new("String::toString");
    internal const string InvokeMemberReference = "String::<invoke-member-reference>";

    // The registered native targets are the sole source of trusted identities.
    private static readonly Lazy<Dictionary<string, TsFunctionValue>> References = new(() =>
        Builtins.Names.Where(name => name.StartsWith(Prefix, StringComparison.Ordinal) && name != InvokeMemberReference && name != ConstructBox && name != IsBox)
            .ToDictionary(name => name, name => new TsFunctionValue(name), StringComparer.Ordinal));

    internal static TsFunctionValue? GetReference(string qualified) =>
        qualified.StartsWith(Prefix, StringComparison.Ordinal) &&
        References.Value.TryGetValue(qualified, out var value) ? value : null;

    internal static bool IsIntrinsicReference(TsValue value) =>
        value is TsFunctionValue function && ReferenceEquals(GetReference(function.FunctionName), function);

    internal static bool IsMethod(string qualified) =>
        GetReference(qualified) is not null;

    internal static bool IsBackingReference(TsValue value) =>
        ReferenceEquals(value, ValueOf) || ReferenceEquals(value, ToStringMethod);

    internal static bool TryBoxIndex(string key, int length, out int index)
    {
        index = 0;
        if (key.Length == 0 || (key.Length > 1 && key[0] == '0')) return false;
        foreach (char c in key)
        {
            int digit = c - '0';
            if ((uint)digit > 9 || index > (int.MaxValue - digit) / 10) return false;
            index = index * 10 + digit;
        }
        return index < length;
    }

    internal static bool IsVirtualBoxProperty(TsObject receiver, string key) =>
        key == "length" || TryBoxIndex(key, receiver.NativeStringBacking!.Value.Length, out _);

    internal static TsValue ReadBox(TsObject receiver, string key)
    {
        string backing = receiver.NativeStringBacking!.Value;
        if (key == "length") return TsValue.FromInt32(backing.Length);
        if (TryBoxIndex(key, backing.Length, out int index))
            return TsValue.FromString(backing[index].ToString());
        if (receiver.Fields.TryGetValue(key, out var own)) return own;
        return key switch
        {
            "valueOf" => ValueOf,
            "toString" => ToStringMethod,
            _ => (TsValue?)GetReference(Prefix + key) ?? TsValue.Void,
        };
    }

    internal static void WriteBox(TsObject receiver, string key, TsValue value)
    {
        if (IsVirtualBoxProperty(receiver, key)) throw Error("TypeError", "Cannot assign to read only String property");
        receiver.SetField(key, value);
    }

    internal static TsValue DeleteBox(TsObject receiver, string key)
    {
        if (IsVirtualBoxProperty(receiver, key)) throw Error("TypeError", "Cannot delete non-configurable String property");
        receiver.Fields.Remove(key);
        return new TsBoolValue(true);
    }

    internal static TsValue BackingWithReceiver(TsValue? receiver) => receiver switch
    {
        TsObjectValue { Value.NativeStringBacking: { } backing } => backing,
        TsStringValue text => text,
        _ => throw ReceiverError(),
    };

    internal static TsValue Read(TsStringValue receiver, string key)
    {
        if (key == "length") return TsValue.FromInt32(receiver.Value.Length);
        if (key.Length != 0 && key[0] is >= '0' and <= '9' && (key[0] != '0' || key.Length == 1))
        {
            int index = 0;
            foreach (char c in key)
            {
                int digit = c - '0';
                if ((uint)digit > 9 || index > (int.MaxValue - digit) / 10)
                    return TsValue.Void;
                index = index * 10 + digit;
            }
            return index < receiver.Value.Length
                ? TsValue.FromString(receiver.Value[index].ToString())
                : TsValue.Void;
        }
        return (TsValue?)GetReference(Prefix + key) ?? TsValue.Void;
    }

    internal static TsValue Read(TsStringValue receiver, TsValue key) => Read(receiver, Text(key));

    internal static string Receiver(TsValue[] args) =>
        args.Length > 0 && args[0] is TsStringValue value ? value.Value : throw ReceiverError();

    internal static TsThrownException ReceiverError() => Error("TypeError", "String method requires a String receiver");

    // This spelling is reserved by the linker via the builtin table; only the VM's
    // dedicated receiver/target/arguments instruction path may dispatch through it.
    internal static TsValue RejectUnscopedMemberReference(TsValue[] _) => throw ReceiverError();

    internal static TsValue InvokeReference(TsFunctionValue target, TsValue? receiver, TsValue[] positional,
        Func<string, Func<TsValue[], TsValue>, TsValue[], TsValue>? invoke = null)
    {
        if (receiver is not (TsStringValue or TsObjectValue { Value.NativeStringBacking: not null }) || !IsIntrinsicReference(target) ||
            !Builtins.TryGet(target.FunctionName, out var function))
            throw ReceiverError();

        var nativeArgs = new TsValue[positional.Length + 1];
        nativeArgs[0] = receiver;
        Array.Copy(positional, 0, nativeArgs, 1, positional.Length);
        return invoke == null ? function(nativeArgs) : invoke(target.FunctionName, function, nativeArgs);
    }

    private static TsThrownException Error(string name, string message)
    {
        var error = new TsObject(name);
        error.SetField("name", TsValue.FromString(name));
        error.SetField("message", TsValue.FromString(message));
        return new TsThrownException(TsValue.FromObject(error));
    }

    internal static readonly TsFunctionValue Root = new("String");
    private static readonly TsFunctionValue FromCharCode = new("String.fromCharCode");
    private static readonly TsFunctionValue FromCodePoint = new("String.fromCodePoint");

    internal static TsFunctionValue? ReadFactory(TsValue receiver, string key) =>
        !ReferenceEquals(receiver, Root) ? null : key switch
        {
            "fromCharCode" => FromCharCode,
            "fromCodePoint" => FromCodePoint,
            _ => null
        };

    internal static bool IsFactoryReference(TsValue value) =>
        ReferenceEquals(value, FromCharCode) || ReferenceEquals(value, FromCodePoint);

    internal static TsValue InvokeFactory(TsValue factory, ReadOnlySpan<TsValue> args, Conversion conversion)
    {
        bool points = ReferenceEquals(factory, FromCodePoint);
        if (!points && !ReferenceEquals(factory, FromCharCode))
            throw new InvalidOperationException("Native String factory requires its intrinsic reference");

        char[] buffer = [];
        int length = 0;
        // Leave room for the CLR string header and terminator in a signed
        // byte size, in addition to the much lower normal execution cap.
        const int maxLength = int.MaxValue / sizeof(char) - 64;

        foreach (var arg in args)
        {
            double number = conversion.ToNumber(arg);
            int unit;
            if (points)
            {
                if (!double.IsFinite(number) || number < 0 || number > 0x10FFFF || number != Math.Truncate(number))
                    throw Error("RangeError", "Invalid code point");
                unit = (int)number;
            }
            else
            {
                double remainder = double.IsFinite(number) ? Math.Truncate(number) % 65536d : 0;
                unit = (int)(remainder < 0 ? remainder + 65536d : remainder);
            }

            int units = unit > 0xFFFF ? 2 : 1;
            int required = checked(length + units);
            if (required > maxLength)
                throw new InvalidOperationException("Memory limit exceeded while constructing String");
            conversion.Charge(units);

            if (required > buffer.Length)
            {
                int capacity = (int)Math.Max(required, Math.Min(maxLength, buffer.Length * 2L));
                long storage = 64 + capacity * 2L;
                conversion.Reserve(storage); // replacement and old buffer overlap during the copy
                conversion.Charge(length);
                var next = new char[capacity];
                buffer.AsSpan(0, length).CopyTo(next);
                if (buffer.Length != 0)
                    conversion.Release(64 + buffer.Length * 2L);
                buffer = next;
            }

            if (units == 1)
                buffer[length++] = (char)unit;
            else
            {
                int pair = unit - 0x10000;
                buffer[length++] = (char)(0xD800 + (pair >> 10));
                buffer[length++] = (char)(0xDC00 + (pair & 0x3FF));
            }
        }

        conversion.Output(length);
        return TsValue.FromString(length == 0 ? string.Empty : new string(buffer, 0, length));
    }

    private static TsValue Slot(TsValue[] args, int index) => index < args.Length ? args[index] : TsValue.Void;

    internal static TsValue ConvertValue(TsValue[] args) =>
        TsValue.FromString(args.Length == 0 ? "" : args[0] is TsRegexValue regex ? NativeRegex.ScriptText(regex) : Text(args[0]));

    internal static TsValue ConvertValue(ReadOnlySpan<TsValue> args, Conversion conversion) =>
        TsValue.FromString(args.Length == 0 ? "" : args[0] is TsRegexValue regex
            ? NativeRegex.ScriptText(regex) : conversion.ToText(args[0]));

    // Only these already selected native operations consume contextual operands.
    internal static bool ConsumesContext(string name) => name is
        "String::charAt" or "String::charCodeAt" or "String::codePointAt" or "String::at" or
        "String::substring" or "String::slice" or "String::repeat" or "String::concat" or
        "String::includes" or "String::startsWith" or "String::endsWith" or
        "String::indexOf" or "String::lastIndexOf" or "String::replace" or "String::replaceAll" or
        "String::padStart" or "String::padEnd" or "String::split";

    internal static TsValue InvokeContextual(string name, TsValue[] args, Conversion conversion) => name switch
    {
        "String::charAt" => CharAt(args, conversion),
        "String::charCodeAt" => CharCodeAt(args, conversion),
        "String::codePointAt" => CodePointAt(args, conversion),
        "String::at" => At(args, conversion),
        "String::substring" => Substring(args, conversion),
        "String::slice" => Slice(args, conversion),
        "String::repeat" => Repeat(args, conversion),
        "String::concat" => Concat(args, conversion),
        "String::includes" => Search(args, SearchKind.Includes, conversion),
        "String::startsWith" => Search(args, SearchKind.Starts, conversion),
        "String::endsWith" => Search(args, SearchKind.Ends, conversion),
        "String::indexOf" => Search(args, SearchKind.IndexOf, conversion),
        "String::lastIndexOf" => Search(args, SearchKind.LastIndexOf, conversion),
        "String::replace" => Replace(args, false, conversion),
        "String::replaceAll" => Replace(args, true, conversion),
        "String::padStart" => Pad(args, true, conversion),
        "String::padEnd" => Pad(args, false, conversion),
        "String::split" => Split(args, conversion),
        _ => throw new InvalidOperationException("String target has no contextual operands")
    };

    // Each operation owns a delta in the live context ledger. Count allocations
    // conservatively until return, including old+new collector capacity at growth
    // and outer collector storage still live across an ordinary managed hook.
    // Nothing here changes property keys or RegExp's established scalar/array text.
    internal sealed class Conversion(ExecutionContext context, Func<TsObjectValue, bool, bool> isProven,
        Func<TsObjectValue, bool, TsValue> convertObject) : IDisposable
    {
        private long _reserved;

        internal static Conversion Create(ExecutionContext context, Func<TsObjectValue, bool, bool> isProven,
            Func<TsObjectValue, bool, TsValue> convertObject)
        {
            const int baseline = 256;
            context.CheckCancellation();
            long pending = checked(context.PendingNativeStringBytes + baseline);
            CheckSpace(context, pending);
            var operation = new Conversion(context, isProven, convertObject) { _reserved = baseline };
            context.PendingNativeStringBytes = pending;
            return operation;
        }

        private static void CheckSpace(ExecutionContext context, long pending)
        {
            long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
            long used = context.Heap.LogicalBytes;
            if (used > limit || pending > limit - used)
                throw new InvalidOperationException("Memory limit exceeded while coercing String argument");
        }

        internal static void CheckActiveSpace(ExecutionContext context, long additional = 0) =>
            CheckSpace(context, checked(context.PendingNativeStringBytes + additional));

        internal void Reserve(long bytes)
        {
            context.CheckCancellation();
            long pending = checked(context.PendingNativeStringBytes + bytes);
            CheckSpace(context, pending);
            _reserved += bytes;
            context.PendingNativeStringBytes = pending;
        }

        internal void Release(long bytes)
        {
            context.PendingNativeStringBytes -= bytes;
            _reserved -= bytes;
        }

        public void Dispose()
        {
            // Dispatch owners use a synchronous using scope. Subtract
            // only this operation's delta, including unwinding on a hook throw.
            context.PendingNativeStringBytes -= _reserved;
            _reserved = 0;
        }

        internal void Charge(long work)
        {
            context.CheckCancellation();
            long used = context.InstructionCount, limit = context.Limits.MaximumInstructions;
            if (used > limit || work > limit - used)
                throw new InvalidOperationException("Execution limit exceeded");
            context.InstructionCount = used + work;
        }

        // The caller gates both operands before consuming either. The
        // paired flag then preserves admission even if an earlier hook
        // removes the last own selector on the other direct operand. It
        // does not affect scalar calls or elements found inside an array.
        internal bool IsLiteral(TsValue value) => IsLiteralPrimitive(value) ||
            value is TsArrayValue or TsMapValue or TsSetValue ||
            value is TsObjectValue receiver && isProven(receiver, false);

        internal string ToText(TsValue value, bool admittedPair = false) =>
            value is TsArrayValue array ? Join(array.Value) : ScalarText(value, admittedPair);

        private string ScalarText(TsValue value, bool admittedPair = false)
        {
            Charge(1);
            if (value is TsObjectValue receiver && isProven(receiver, admittedPair))
            {
                value = convertObject(receiver, true);
                Reserve(0); // hooks may have allocated in the same live execution heap
            }
            if (value is TsMapValue) return "[object Map]";
            if (value is TsSetValue) return "[object Set]";
            if (value is TsStringValue text) return text.Value;

            if (value is TsBigIntValue integer)
            {
                long bits = integer.Value.GetBitLength();
                long words = bits / 32;
                Charge(1 + bits + words * words);
                Reserve(256 + 4 * (bits / 3 + 2));
            }
            else Reserve(256); // bounded primitive formatting scratch
            return Text(value);
        }

        internal double ToNumber(TsValue value, bool admittedPair = false)
        {
            Charge(1);
            if (value is TsObjectValue receiver && isProven(receiver, admittedPair))
            {
                value = convertObject(receiver, false);
                Reserve(0);
            }
            if (value is TsArrayValue array)
            {
                string joined = Join(array.Value);
                return Parse(joined);
            }
            if (value is TsStringValue text) return Parse(text.Value);
            return Number(value);
        }

        private double Parse(string text)
        {
            Charge(text.Length);
            Reserve(128 + 8L * text.Length);
            return EcmaNumberText.Parse(text);
        }

        private struct Level(TsArray array)
        {
            internal readonly TsArray Array = array;
            internal readonly int Length = array.Count;
            internal int Next;
        }

        private string Join(TsArray array)
        {
            Reserve(256 + 8 * 128);
            var active = new HashSet<TsArray>(8, ReferenceEqualityComparer.Instance);
            var levels = new Level[8];
            var result = new StringBuilder();
            int depth = 0;

            void Push(TsArray next)
            {
                if (depth == levels.Length)
                {
                    int size = checked(depth * 2);
                    Reserve(128L * size);
                    Charge(depth);
                    Array.Resize(ref levels, size);
                    active.EnsureCapacity(size);
                }
                active.Add(next);
                levels[depth++] = new Level(next);
            }

            Push(array);
            while (depth != 0)
            {
                Charge(1);
                ref var level = ref levels[depth - 1];
                if (level.Next >= level.Length)
                {
                    active.Remove(level.Array);
                    levels[--depth] = default;
                    continue;
                }

                int slot = level.Next++;
                if (slot != 0) Append(result, ",".AsSpan());
                if (level.Array.IsHole(slot)) continue;
                var value = level.Array.Get(slot);
                if (value is TsNull or TsVoid) continue;
                if (value is TsArrayValue nested)
                {
                    if (!active.Contains(nested.Value)) Push(nested.Value);
                    continue;
                }
                Append(result, ScalarText(value).AsSpan());
            }
            return Finish(result);
        }

        internal void Append(StringBuilder target, ReadOnlySpan<char> piece)
        {
            Charge(piece.Length);
            int size = checked(target.Length + piece.Length);
            if (size > target.Capacity)
            {
                int capacity = (int)Math.Max(size, Math.Min(int.MaxValue, target.Capacity * 2L));
                Reserve(64 + capacity * 2L);
                target.EnsureCapacity(capacity);
            }
            target.Append(piece);
        }

        internal string Finish(StringBuilder target)
        {
            Output(target.Length);
            return target.ToString();
        }

        internal void Output(int length)
        {
            Charge(length);
            Reserve(64 + 2L * length);
        }
    }

    // RegExp-local default conversion reuses the established primitive/array
    // formatting without opt-in for any existing callers (including recursion).
    internal static string RegExpDefaultText(TsValue value) => Text(value);

    private static string Text(TsValue value) => value switch
    {
        TsStringValue s => s.Value,
        TsFloat64Value number => Uint8ArrayOperations.CanonicalNumberText(number.Value),
        TsFloat32Value number => Uint8ArrayOperations.CanonicalNumberText(number.Value),
        TsInt32Value number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsInt64Value number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsUInt64Value number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsDecimalValue number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsBigIntValue number => number.Value.ToString(CultureInfo.InvariantCulture),
        TsBoolValue boolean => boolean.Value ? "true" : "false",
        TsNull => "null",
        TsVoid => "undefined",
        TsArrayValue array => ArrayText(array.Value),
        TsObjectValue { Value.TypeName: "Object" } => "[object Object]",
        _ => value.ToString(),
    };

    private static string ArrayText(TsArray array)
    {
        var buffer = new StringBuilder();
        // Stack traversal preserves join semantics without reentering CLR or script
        // conversions. On a back-edge the nested array contributes an empty field.
        var active = new HashSet<TsArray>(ReferenceEqualityComparer.Instance) { array };
        var pending = new Stack<(TsArray Array, int Next)>();
        pending.Push((array, 0));
        while (pending.TryPop(out var frame))
        {
            for (int i = frame.Next; i < frame.Array.Count; i++)
            {
                if (i > 0) buffer.Append(',');
                if (frame.Array.IsHole(i)) continue;
                var value = frame.Array.Get(i);
                if (value is TsNull or TsVoid) continue;
                if (value is TsArrayValue nested)
                {
                    if (!active.Add(nested.Value)) continue;
                    pending.Push((frame.Array, i + 1));
                    frame = (nested.Value, 0);
                    i = -1;
                    continue;
                }
                buffer.Append(Text(value));
            }
            active.Remove(frame.Array);
        }
        return buffer.ToString();
    }

    private static double Number(TsValue value) => value switch
    {
        TsNull => 0d,
        TsStringValue s => EcmaNumberText.Parse(s.Value),
        TsBoolValue b => b.Value ? 1d : 0d,
        TsInt32Value n => n.Value,
        TsInt64Value n => n.Value,
        TsUInt64Value n => n.Value,
        TsFloat64Value n => n.Value,
        TsFloat32Value n => n.Value,
        TsDecimalValue n => (double)n.Value,
        TsBigIntValue => throw Error("TypeError", "Cannot convert a BigInt value to a number"),
        _ => double.NaN,
    };

    private static double Integer(TsValue value, Conversion? conversion)
    {
        double number = conversion == null ? Number(value) : conversion.ToNumber(value);
        return double.IsNaN(number) ? 0d : Math.Truncate(number);
    }

    private static int Clamp(TsValue value, int length, Conversion? conversion) => (int)Math.Clamp(Integer(value, conversion), 0d, length);

    private static int RelativeBound(TsValue value, int length, Conversion? conversion)
    {
        double index = Integer(value, conversion);
        return (int)Math.Clamp(index < 0 ? index + length : index, 0d, length);
    }

    internal static TsValue CharAt(TsValue[] args) => CharAt(args, null);

    private static TsValue CharAt(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        double index = Integer(Slot(args, 1), conversion);
        return TsValue.FromString(index >= 0d && index < text.Length ? text[(int)index].ToString() : "");
    }

    internal static TsValue CharCodeAt(TsValue[] args) => CharCodeAt(args, null);

    private static TsValue CharCodeAt(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        double index = Integer(Slot(args, 1), conversion);
        return index >= 0d && index < text.Length ? TsValue.FromInt32(text[(int)index]) : TsValue.FromFloat64(double.NaN);
    }

    internal static TsValue CodePointAt(TsValue[] args) => CodePointAt(args, null);

    private static TsValue CodePointAt(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        double index = Integer(Slot(args, 1), conversion);
        if (index < 0d || index >= text.Length) return TsValue.Void;
        int i = (int)index;
        char unit = text[i];
        return TsValue.FromInt32(char.IsHighSurrogate(unit) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])
            ? char.ConvertToUtf32(unit, text[i + 1]) : unit);
    }

    internal static TsValue At(TsValue[] args) => At(args, null);

    private static TsValue At(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        double index = Integer(Slot(args, 1), conversion);
        if (index < 0d) index += text.Length;
        return index >= 0d && index < text.Length ? TsValue.FromString(text[(int)index].ToString()) : TsValue.Void;
    }

    internal static TsValue Substring(TsValue[] args) => Substring(args, null);

    private static TsValue Substring(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        int start = Clamp(Slot(args, 1), text.Length, conversion);
        var endValue = Slot(args, 2);
        int end = endValue is TsVoid ? text.Length : Clamp(endValue, text.Length, conversion);
        if (start > end) (start, end) = (end, start);
        return TsValue.FromString(text[start..end]);
    }

    internal static TsValue Slice(TsValue[] args) => Slice(args, null);

    private static TsValue Slice(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        int start = RelativeBound(Slot(args, 1), text.Length, conversion);
        var endValue = Slot(args, 2);
        int end = endValue is TsVoid ? text.Length : RelativeBound(endValue, text.Length, conversion);
        return TsValue.FromString(start >= end ? "" : text[start..end]);
    }

    internal static TsValue Repeat(TsValue[] args) => Repeat(args, null);

    private static TsValue Repeat(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        double count = Integer(Slot(args, 1), conversion);
        if (count < 0d) throw Error("RangeError", "String.repeat count must not be negative");
        if (!double.IsFinite(count)) throw Error("RangeError", "Invalid String.repeat count");
        if (count == 0d || text.Length == 0) return TsValue.FromString("");
        if (count > int.MaxValue / text.Length) throw Error("RangeError", "Invalid String.repeat length");
        conversion?.Output(text.Length * (int)count);
        return TsValue.FromString(string.Create(text.Length * (int)count, text, static (destination, original) =>
        {
            for (int offset = 0; offset < destination.Length; offset += original.Length)
                original.AsSpan().CopyTo(destination[offset..]);
        }));
    }

    internal static TsValue Concat(TsValue[] args) => Concat(args, null);

    private static TsValue Concat(TsValue[] args, Conversion? conversion)
    {
        string receiver = Receiver(args);
        if (conversion == null)
        {
            var legacy = new StringBuilder(receiver);
            for (int i = 1; i < args.Length; i++) legacy.Append(Text(args[i]));
            return TsValue.FromString(legacy.ToString());
        }
        conversion.Reserve(128);
        var result = new StringBuilder();
        conversion.Append(result, receiver.AsSpan());
        for (int i = 1; i < args.Length; i++)
            conversion.Append(result, conversion.ToText(args[i]).AsSpan());
        return TsValue.FromString(conversion.Finish(result));
    }

    internal enum SearchKind { Includes, Starts, Ends, IndexOf, LastIndexOf }

    internal static TsValue Search(TsValue[] args, SearchKind kind) => Search(args, kind, null);

    private static TsValue Search(TsValue[] args, SearchKind kind, Conversion? conversion)
    {
        string text = Receiver(args);
        var needleValue = Slot(args, 1);
        if (needleValue is TsRegexValue && kind is SearchKind.Includes or SearchKind.Starts or SearchKind.Ends)
            throw Error("TypeError", "A String search argument must not be a regular expression");

        string needle = conversion == null ? Text(needleValue) : conversion.ToText(needleValue);
        var positionValue = Slot(args, 2);
        if (kind == SearchKind.LastIndexOf)
        {
            double position = conversion == null ? Number(positionValue) : conversion.ToNumber(positionValue);
            int maxStart = text.Length - needle.Length;
            if (maxStart < 0) return TsValue.FromInt32(-1);
            int bound = double.IsNaN(position) ? maxStart : (int)Math.Clamp(Math.Truncate(position), 0d, maxStart);
            return TsValue.FromInt32(needle.Length == 0
                ? bound
                : text.AsSpan(0, bound + needle.Length).LastIndexOf(needle.AsSpan(), StringComparison.Ordinal));
        }
        if (kind == SearchKind.Ends)
        {
            int end = positionValue is TsVoid ? text.Length : Clamp(positionValue, text.Length, conversion);
            return TsValue.FromBool(text.AsSpan(0, end).EndsWith(needle.AsSpan(), StringComparison.Ordinal));
        }

        int start = Clamp(positionValue, text.Length, conversion);
        return kind switch
        {
            SearchKind.Starts => TsValue.FromBool(text.AsSpan(start).StartsWith(needle.AsSpan(), StringComparison.Ordinal)),
            SearchKind.Includes => TsValue.FromBool(needle.Length == 0 || text.IndexOf(needle, start, StringComparison.Ordinal) >= 0),
            _ => TsValue.FromInt32(needle.Length == 0 ? start : text.IndexOf(needle, start, StringComparison.Ordinal)),
        };
    }

    private static bool IsLiteralPrimitive(TsValue value) => value is TsStringValue or TsBoolValue or TsNull or TsVoid
        or TsInt32Value or TsInt64Value or TsUInt64Value or TsDecimalValue or TsFloat32Value or TsFloat64Value or TsBigIntValue;

    internal static TsValue Replace(TsValue[] args, bool all) => Replace(args, all, null);

    private static TsValue Replace(TsValue[] args, bool all, Conversion? conversion)
    {
        string text = Receiver(args);
        var needleValue = Slot(args, 1);
        var replacementValue = Slot(args, 2);
        if (conversion != null && (!conversion.IsLiteral(needleValue) || !conversion.IsLiteral(replacementValue)))
            return Replace(args, all); // retain the exact coupled legacy exotic behavior
        bool primitivePair = IsLiteralPrimitive(needleValue) && IsLiteralPrimitive(replacementValue);
        string needle = conversion != null ? conversion.ToText(needleValue, admittedPair: true) :
            primitivePair ? Text(needleValue) : Builtins.S(needleValue);
        // For admitted operands, replacement conversion is observable even
        // if the selected needle never occurs. Legacy exotic behavior is separate.
        string? admittedReplacement = conversion?.ToText(replacementValue, admittedPair: true);

        // Keep both operands on the legacy conversion path when either is
        // outside the primitive pair. replaceAll's old CLR fallback treated
        // template tokens literally (and had its original operand arity).
        if (conversion == null && all && !primitivePair)
            return TsValue.FromString(text.Replace(needle, Builtins.S(args[2])));

        int match = needle.Length == 0 ? 0 : text.IndexOf(needle, StringComparison.Ordinal);
        if (match < 0) return TsValue.FromString(text);
        // Single replace still interprets template tokens after finding the
        // first match, including when this legacy path uses an object operand.
        string replacement = admittedReplacement ?? (primitivePair ? Text(replacementValue) : Builtins.S(replacementValue));
        conversion?.Reserve(128);
        var result = new StringBuilder();
        int consumed = 0;
        while (true)
        {
            Push(result, text.AsSpan(consumed, match - consumed), conversion);
            consumed = match + needle.Length;
            AppendReplacement(result, replacement, text, match, consumed, conversion);
            if (!all || (needle.Length == 0 && match == text.Length)) break;
            match = needle.Length == 0 ? match + 1 : text.IndexOf(needle, consumed, StringComparison.Ordinal);
            if (match < 0) break;
        }
        Push(result, text.AsSpan(consumed), conversion);
        return TsValue.FromString(conversion == null ? result.ToString() : conversion.Finish(result));
    }

    private static void Push(StringBuilder result, ReadOnlySpan<char> piece, Conversion? conversion)
    {
        if (conversion == null) result.Append(piece);
        else conversion.Append(result, piece);
    }

    private static void AppendReplacement(StringBuilder result, string template, string text, int match, int tail, Conversion? conversion)
    {
        conversion?.Charge(template.Length);
        int literalStart = 0;
        for (int i = 0; i < template.Length - 1; i++)
        {
            if (template[i] != '$') continue;
            char token = template[i + 1];
            if (token is not ('$' or '&' or '`' or '\'')) continue;
            Push(result, template.AsSpan(literalStart, i - literalStart), conversion);
            switch (token)
            {
                case '$': Push(result, "$".AsSpan(), conversion); break;
                case '&': Push(result, text.AsSpan(match, tail - match), conversion); break;
                case '`': Push(result, text.AsSpan(0, match), conversion); break;
                case '\'': Push(result, text.AsSpan(tail), conversion); break;
            }
            literalStart = ++i + 1;
        }
        Push(result, template.AsSpan(literalStart), conversion);
    }

    internal static TsValue Pad(TsValue[] args, bool before) => Pad(args, before, null);

    private static TsValue Pad(TsValue[] args, bool before, Conversion? conversion)
    {
        string text = Receiver(args);
        double width = Integer(Slot(args, 1), conversion);
        if (width <= text.Length) return TsValue.FromString(text);
        var fillValue = Slot(args, 2);
        string fill = fillValue is TsVoid ? " " : conversion == null ? Text(fillValue) : conversion.ToText(fillValue);
        if (fill.Length == 0) return TsValue.FromString(text);
        if (width > int.MaxValue) throw Error("RangeError", "Invalid String padding length");

        conversion?.Output((int)width);
        return TsValue.FromString(string.Create((int)width, (text, fill, before), static (destination, state) =>
        {
            int pad = destination.Length - state.text.Length;
            var part = state.before ? destination[..pad] : destination[state.text.Length..];
            state.text.AsSpan().CopyTo(state.before ? destination[pad..] : destination);
            for (int offset = 0; offset < part.Length;)
            {
                int count = Math.Min(state.fill.Length, part.Length - offset);
                state.fill.AsSpan(0, count).CopyTo(part[offset..]);
                offset += count;
            }
        }));
    }

    private static uint SplitLimit(TsValue value, Conversion? conversion)
    {
        if (value is TsVoid) return uint.MaxValue;
        // These additional host integer/decimal carriers need not round through Double.
        if (value is TsUInt64Value u) return unchecked((uint)u.Value);
        if (value is TsInt64Value l) return unchecked((uint)l.Value);
        if (value is TsDecimalValue m)
        {
            const decimal modulus = 4294967296m;
            decimal remainder = decimal.Truncate(m.Value) % modulus;
            return (uint)(remainder < 0m ? remainder + modulus : remainder);
        }

        double number = conversion == null ? Number(value) : conversion.ToNumber(value, admittedPair: true);
        if (!double.IsFinite(number)) return 0;
        const double range = 4294967296d;
        double reduced = Math.Truncate(number) % range;
        return (uint)(reduced < 0d ? reduced + range : reduced);
    }

    internal static TsValue Split(TsValue[] args) => Split(args, null);

    private static TsValue Split(TsValue[] args, Conversion? conversion)
    {
        string text = Receiver(args);
        var separator = Slot(args, 1);
        // A nonprimitive separator keeps the old literal fallback, including
        // the original limit behavior and exact dense backing array capacity.
        if (conversion != null && (!conversion.IsLiteral(separator) || !conversion.IsLiteral(Slot(args, 2))))
            return Split(args); // no new behavior on the legacy exotic path
        if (conversion == null && !IsLiteralPrimitive(separator))
        {
            string delimiter = Builtins.S(separator);
            var legacyParts = delimiter.Length == 0
                ? text.Select(unit => unit.ToString()).ToArray()
                : text.Split(delimiter);
            var legacy = new TsArray(legacyParts.Length);
            foreach (var part in legacyParts) legacy.Add(TsValue.FromString(part));
            return new TsArrayValue(legacy);
        }

        uint limit = SplitLimit(Slot(args, 2), conversion);
        // Limit then separator, even at zero. Undefined has no observable text hook.
        string? admittedSeparator = conversion != null && separator is not TsVoid
            ? conversion.ToText(separator, admittedPair: true) : null;
        if (limit == 0)
        {
            conversion?.Reserve(128);
            return new TsArrayValue(new TsArray(0));
        }
        if (separator is TsVoid)
        {
            conversion?.Reserve(128);
            var whole = new TsArray(1);
            whole.Add(TsValue.FromString(text));
            return new TsArrayValue(whole);
        }

        string split = admittedSeparator ?? Text(separator);
        if (split.Length == 0)
        {
            int count = (int)Math.Min(limit, (uint)text.Length);
            conversion?.Charge(count);
            conversion?.Reserve(128 + 128L * count);
            var units = new TsArray(count);
            for (int i = 0; i < count; i++) units.Add(TsValue.FromString(text[i].ToString()));
            return new TsArrayValue(units);
        }

        conversion?.Reserve(256);
        var parts = new TsArray((int)Math.Min(limit, 4u));
        int start = 0;
        do
        {
            int match = text.IndexOf(split, start, StringComparison.Ordinal);
            if (match < 0)
            {
                conversion?.Output(text.Length - start);
                conversion?.Reserve(96);
                parts.Add(TsValue.FromString(text[start..]));
                break;
            }
            conversion?.Output(match - start);
            conversion?.Reserve(96);
            parts.Add(TsValue.FromString(text[start..match]));
            start = match + split.Length;
        } while ((uint)parts.Count < limit);
        return new TsArrayValue(parts);
    }
}
