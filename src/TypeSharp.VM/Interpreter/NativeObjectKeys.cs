using System.Globalization;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// Object.keys / values / entries (and the assign, hasOwn and fromEntries natives
// NativeObjectAssign.cs) share one enumeration core: which own properties a
// value has, in which order, and what that costs.
internal static partial class NativeObjectKeys
{
    // The owner cannot be spelled as an ordinary source identifier.
    internal const string Prefix = "<object-keys>::";
    internal const string Name = Prefix + "keys";
    internal const string ValuesName = Prefix + "values";
    internal const string EntriesName = Prefix + "entries";
    internal const string AssignName = Prefix + "assign";
    internal const string HasOwnName = Prefix + "hasOwn";
    internal const string FromEntriesName = Prefix + "fromEntries";
    private const long ArrayBaseBytes = 160; // array (incl. owner/epoch), backing header and wrapper
    private const long StringWrapperBytes = 32;
    private const long GeneratedIndexBytes = 48; // backing/header and up to 10 UTF-16 digits
    private const long SlotBytes = 8;

    internal static bool IsName(string name) => name.StartsWith(Prefix, StringComparison.Ordinal);

    internal static IEnumerable<string> AllNames =>
        [Name, ValuesName, EntriesName, AssignName, HasOwnName, FromEntriesName];

    internal static TsValue Standalone(TsValue[] _) =>
        throw Builtins.ArrayScriptError("TypeError", "Object.keys requires a live execution");

    internal static Func<TsValue[], TsValue> StandaloneFor(string function) => _ =>
        throw Builtins.ArrayScriptError("TypeError", $"Object.{function} requires a live execution");

    internal static TsValue InvokeNamed(string name, TsValue[] args, ExecutionContext context,
        Func<string, TsValue, bool>? targetSetter = null) => name switch
    {
        Name => Invoke(args, context),
        ValuesName => InvokeValues(args, context),
        EntriesName => InvokeEntries(args, context),
        AssignName => InvokeAssign(args, context, targetSetter),
        HasOwnName => InvokeHasOwn(args, context),
        FromEntriesName => InvokeFromEntries(args, context),
        _ => throw new InvalidOperationException($"Unknown object native '{name}'")
    };

    private static TsThrownException Limit(string function) =>
        Builtins.ArrayScriptError("RangeError", $"Object.{function} exceeds supported memory limits");

    private static TsThrownException Unsupported(string function) =>
        Builtins.ArrayScriptError("TypeError", $"Object.{function} requires a supported ordinary value");

    internal static TsThrownException NullOrUndefined() =>
        Builtins.ArrayScriptError("TypeError", "Cannot convert undefined or null to object");

    internal static void CheckSpace(ExecutionContext context, long extra, string function = "keys")
    {
        context.CheckCancellation();
        long used = context.Heap.LogicalBytes;
        long pending = checked(context.PendingNativeStringBytes +
            context.PendingBigIntBytes + context.PendingUint8ArrayBytes);
        long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
        if (used < 0 || pending < 0 || used > limit || pending > limit - used || extra > limit - used - pending)
            throw Limit(function);
    }

    internal static void Debit(ExecutionContext context, long work)
    {
        context.CheckCancellation();
        long used = context.InstructionCount;
        long ceiling = context.Limits.MaximumInstructions;
        if (used < 0 || used > ceiling || work > ceiling - used)
            throw new InvalidOperationException("Execution limit exceeded");
        context.InstructionCount = checked(used + work);
    }

    // The single place that decides which own slots are invisible to every
    // enumeration (keys, values, entries, assign, spread, for-in). Runtime
    // private slots, and the non-enumerable `message` and `cause` of error
    // objects (RT-12; a user field literally named `message` on an Error
    // subclass is hidden too).
    internal static bool IsHiddenKey(TsObject owner, string key) =>
        key.StartsWith("\uE000private:", StringComparison.Ordinal) || ErrorMembers.IsHiddenKey(owner, key);

    // Objects whose script-visible own keys are exactly their Fields entries.
    // Branded natives keep their own storage and are not enumerable here.
    internal static bool IsPlainFieldsObject(TsObject value) =>
        value.NativeStringBacking == null && value.NativeDateTimestamp == null && value.NativeUrlSearchParams == null;

    private readonly record struct Key(string Text, uint Index, int Ordinal, TsValue? Value)
    {
        internal int CompareTo(Key other) =>
            Index == other.Index ? Ordinal.CompareTo(other.Ordinal) : Index.CompareTo(other.Index);
    }

    internal static uint CanonicalIndex(string text)
    {
        if (text.Length is 0 or > 10 || (text.Length > 1 && text[0] == '0')) return uint.MaxValue;
        ulong index = 0;
        foreach (char c in text)
        {
            if ((uint)(c - '0') > 9) return uint.MaxValue;
            index = index * 10 + (uint)(c - '0');
        }
        return index < uint.MaxValue ? (uint)index : uint.MaxValue;
    }

    private enum Mode { Keys, Values, Entries }
    private enum SourceKind { Tracked, Fields, Array, Text, Empty }

    private readonly record struct Source(SourceKind Kind, TsObject? Object, OrdinaryObjectKeyOrder? Order,
        TsArray? Array, string? Text, int Count, int Span)
    {
        // Keys that come from a dictionary-like source need ordering work.
        internal bool IsKeyed => Kind is SourceKind.Tracked or SourceKind.Fields;
    }

    // Classifies a value and counts its own enumerable slots. The ordered view
    // is authoritative; without it an object is enumerated in Fields insertion
    // order, which is only trusted while nothing was ever deleted from it.
    private static Source Classify(TsValue value, ExecutionContext context, string function)
    {
        switch (value)
        {
            case TsObjectValue obj when obj.Value.OrdinaryObjectKeys is { } view &&
                view.IsCurrent(context) && view.Count == obj.Value.Fields.Count:
                return new(SourceKind.Tracked, obj.Value, view, null, null, view.Count, 0);
            case TsObjectValue obj when IsPlainFieldsObject(obj.Value) && !obj.Value.FieldOrderDirty:
            {
                int count = 0;
                foreach (var field in obj.Value.Fields)
                {
                    Debit(context, 1);
                    if (!IsHiddenKey(obj.Value, field.Key)) count++;
                }
                return new(SourceKind.Fields, obj.Value, null, null, null, count, 0);
            }
            case TsArrayValue items when items.Value.IsLiveOrdinaryArray(context.Heap):
            {
                var array = items.Value;
                int span = array.Count, count = 0;
                for (int i = 0; i < span; i++)
                {
                    Debit(context, 1);
                    if (!array.IsHole(i)) count++;
                }
                return new(SourceKind.Array, null, null, array, null, count, span);
            }
            case TsStringValue text:
                return new(SourceKind.Text, null, null, null, text.Value, text.Value.Length, text.Value.Length);
            case TsBoolValue or TsInt32Value or TsInt64Value or TsUInt64Value or
                TsFloat32Value or TsFloat64Value or TsDecimalValue or TsBigIntValue:
                return new(SourceKind.Empty, null, null, null, null, 0, 0);
            case TsObjectValue lost when IsPlainFieldsObject(lost.Value) && lost.Value.FieldOrderDirty:
                throw Builtins.ArrayScriptError("TypeError",
                    $"Object.{function}: object lost a property; enumeration order unknown");
            case TsNull or TsVoid:
                throw NullOrUndefined();
            default:
                throw Unsupported(function);
        }
    }

    internal static TsValue Invoke(TsValue[] args, ExecutionContext context) => Run(Mode.Keys, args, context);
    internal static TsValue InvokeValues(TsValue[] args, ExecutionContext context) => Run(Mode.Values, args, context);
    internal static TsValue InvokeEntries(TsValue[] args, ExecutionContext context) => Run(Mode.Entries, args, context);

    private static string FunctionName(Mode mode) => mode switch
    {
        Mode.Keys => "keys", Mode.Values => "values", _ => "entries"
    };

    private static TsValue Run(Mode mode, TsValue[] args, ExecutionContext context)
    {
        context.CheckCancellation();
        string function = FunctionName(mode);
        if (args.Length == 0) throw NullOrUndefined();
        var source = Classify(args[0], context, function);
        int count = source.Count;
        if (count > Array.MaxLength) throw Limit(function);

        bool generatedKeys = !source.IsKeyed;
        bool generatedValues = source.Kind == SourceKind.Text && mode != Mode.Keys;
        long retained, pairBytes = 0;
        if (mode == Mode.Keys)
            retained = checked(ArrayBaseBytes + count * (SlotBytes + StringWrapperBytes + (generatedKeys ? GeneratedIndexBytes : 0)));
        else
        {
            long valueExtra = generatedValues ? StringWrapperBytes + GeneratedIndexBytes : 0;
            if (mode == Mode.Values)
                retained = checked(ArrayBaseBytes + count * (SlotBytes + valueExtra));
            else
            {
                pairBytes = checked(ArrayBaseBytes + 2 * SlotBytes + StringWrapperBytes +
                    (generatedKeys ? GeneratedIndexBytes : 0) + valueExtra);
                retained = checked(ArrayBaseBytes + count * (SlotBytes + pairBytes));
            }
        }
        long scratch = source.IsKeyed && count != 0
            ? checked(32L + count * (mode == Mode.Keys ? 24L : 32L)) : 0;
        long reserve = checked(retained + scratch);
        CheckSpace(context, reserve, function);
        context.PendingNativeStringBytes += reserve;
        try
        {
            Debit(context, checked((long)count + (scratch == 0 ? 0 : count))); // CLR zeroing
            TsValue[] result = count == 0 ? [] : new TsValue[count];
            if (source.IsKeyed && count != 0)
            {
                Key[] keys = CollectKeys(source, context, mode != Mode.Keys);
                Sort(keys, context);
                for (int i = 0; i < keys.Length; i++)
                {
                    Debit(context, mode == Mode.Entries ? 3 : 1);
                    result[i] = mode switch
                    {
                        Mode.Keys => TsValue.FromString(keys[i].Text),
                        Mode.Values => keys[i].Value ?? TsValue.Void,
                        _ => TsArray.CreateOwnedObjectKeys(
                            [TsValue.FromString(keys[i].Text), keys[i].Value ?? TsValue.Void], context.Heap, pairBytes)
                    };
                }
            }
            else if (!source.IsKeyed)
            {
                int next = 0;
                for (int i = 0; i < source.Span; i++)
                {
                    Debit(context, mode == Mode.Entries ? 3 : 1);
                    if (source.Array != null && source.Array.IsHole(i)) continue;
                    string index = i.ToString(CultureInfo.InvariantCulture);
                    TsValue item = source.Array != null ? source.Array.Get(i) : TsValue.FromString(source.Text![i].ToString());
                    result[next++] = mode switch
                    {
                        Mode.Keys => TsValue.FromString(index),
                        Mode.Values => item,
                        _ => TsArray.CreateOwnedObjectKeys([TsValue.FromString(index), item], context.Heap, pairBytes)
                    };
                }
            }

            context.CheckCancellation();
            // Transfer the prebuilt exact-size buffer into an ordinary owned array.
            long outer = mode == Mode.Entries ? checked(ArrayBaseBytes + count * SlotBytes) : retained;
            return TsArray.CreateOwnedObjectKeys(result, context.Heap, outer);
        }
        finally
        {
            context.PendingNativeStringBytes -= reserve;
        }
    }

    // Own keyed slots in raw (unsorted) order; `Ordinal` is the tiebreak that
    // keeps insertion order among keys that are not array indices.
    private static Key[] CollectKeys(Source source, ExecutionContext context, bool withValues)
    {
        var keys = new Key[source.Count];
        int i = 0;
        var fields = source.Object!.Fields;
        if (source.Order != null)
        {
            for (var node = source.Order.First; node != null; node = node.Next)
            {
                Debit(context, 1);
                string text = node.Text;
                TsValue? value = null;
                if (withValues)
                {
                    Debit(context, 1);
                    value = fields[text];
                }
                keys[i] = new Key(text, CanonicalIndex(text), i, value);
                i++;
            }
        }
        else
        {
            foreach (var field in fields)
            {
                Debit(context, 1);
                if (IsHiddenKey(source.Object, field.Key)) continue;
                keys[i] = new Key(field.Key, CanonicalIndex(field.Key), i, withValues ? field.Value : null);
                i++;
            }
        }
        return keys;
    }

    // In-place heapsort, where every visited tree level can be interrupted.
    private static void Sort(Key[] keys, ExecutionContext context)
    {
        for (int i = keys.Length / 2 - 1; i >= 0; i--)
            Sift(i, keys.Length);
        for (int end = keys.Length - 1; end > 0; end--)
        {
            Debit(context, 1);
            (keys[0], keys[end]) = (keys[end], keys[0]);
            Sift(0, end);
        }

        void Sift(int root, int length)
        {
            while (root < length / 2)
            {
                Debit(context, 1);
                int child = 2 * root + 1;
                if (child + 1 < length && keys[child].CompareTo(keys[child + 1]) < 0)
                    child++;
                if (keys[root].CompareTo(keys[child]) >= 0) break;
                (keys[root], keys[child]) = (keys[child], keys[root]);
                root = child;
            }
        }
    }
}
