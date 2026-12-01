using System.Globalization;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativeObjectKeys
{
    // The owner cannot be spelled as an ordinary source identifier.
    internal const string Name = "<object-keys>::keys";
    private const long ArrayBaseBytes = 160; // array (incl. owner/epoch), backing header and wrapper
    private const long StringWrapperBytes = 32;
    private const long GeneratedIndexBytes = 48; // backing/header and up to 10 UTF-16 digits

    internal static TsValue Standalone(TsValue[] _) =>
        throw Builtins.ArrayScriptError("TypeError", "Object.keys requires a live execution");

    private static TsThrownException Limit() =>
        Builtins.ArrayScriptError("RangeError", "Object.keys exceeds supported memory limits");

    private static TsThrownException Unsupported() =>
        Builtins.ArrayScriptError("TypeError", "Object.keys requires a supported ordinary value");

    internal static void CheckSpace(ExecutionContext context, long extra)
    {
        context.CheckCancellation();
        long used = context.Heap.LogicalBytes;
        long pending = checked(context.PendingNativeStringBytes +
            context.PendingBigIntBytes + context.PendingUint8ArrayBytes);
        long limit = Math.Min(context.Heap.MaxBytes, context.Limits.MaximumMemoryBytes);
        if (used < 0 || pending < 0 || used > limit || pending > limit - used || extra > limit - used - pending)
            throw Limit();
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

    private readonly record struct Key(string Text, uint Index, int Ordinal)
    {
        internal int CompareTo(Key other) =>
            Index == other.Index ? Ordinal.CompareTo(other.Ordinal) : Index.CompareTo(other.Index);
    }

    private static uint CanonicalIndex(string text)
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

    internal static TsValue Invoke(TsValue[] args, ExecutionContext context)
    {
        context.CheckCancellation();
        if (args.Length == 0) throw Unsupported();

        TsArray? array = null;
        OrdinaryObjectKeyOrder? order = null;
        int count;
        int span = 0;
        switch (args[0])
        {
            case TsObjectValue obj when obj.Value.OrdinaryObjectKeys is { } view &&
                view.IsCurrent(context) && view.Count == obj.Value.Fields.Count:
                order = view;
                count = view.Count;
                break;
            case TsArrayValue items when items.Value.IsLiveOrdinaryArray(context.Heap):
                array = items.Value;
                span = array.Count;
                count = 0;
                for (int i = 0; i < span; i++)
                {
                    Debit(context, 1);
                    if (!array.IsHole(i)) count++;
                }
                break;
            case TsStringValue text:
                span = count = text.Value.Length;
                break;
            case TsBoolValue or TsInt32Value or TsInt64Value or TsUInt64Value or
                TsFloat32Value or TsFloat64Value or TsDecimalValue or TsBigIntValue:
                count = 0;
                break;
            default:
                throw Unsupported();
        }

        if (count > Array.MaxLength) throw Limit();
        long retained = checked(ArrayBaseBytes +
            count * (8L + StringWrapperBytes + (order == null ? GeneratedIndexBytes : 0)));
        long scratch = order != null && count != 0 ? checked(32L + count * 24L) : 0;
        long reserve = checked(retained + scratch);
        CheckSpace(context, reserve);
        context.PendingNativeStringBytes += reserve;
        try
        {
            Debit(context, checked((long)count + (scratch == 0 ? 0 : count))); // CLR zeroing
            TsValue[] result = count == 0 ? [] : new TsValue[count];
            if (order != null && count != 0)
            {
                Key[] keys = new Key[count];
                int i = 0;
                for (var node = order.First; node != null; node = node.Next)
                {
                    Debit(context, 1);
                    var key = node.Text;
                    keys[i] = new Key(key, CanonicalIndex(key), i);
                    i++;
                }
                Sort(keys, context);
                for (i = 0; i < keys.Length; i++)
                {
                    Debit(context, 1);
                    result[i] = TsValue.FromString(keys[i].Text);
                }
            }
            else if (order == null)
            {
                int next = 0;
                for (int i = 0; i < span; i++)
                {
                    Debit(context, 1);
                    if (array == null || !array.IsHole(i))
                        result[next++] = TsValue.FromString(i.ToString(CultureInfo.InvariantCulture));
                }
            }

            context.CheckCancellation();
            // Transfer the prebuilt exact-size buffer into an ordinary owned array.
            return TsArray.CreateOwnedObjectKeys(result, context.Heap, retained);
        }
        finally
        {
            context.PendingNativeStringBytes -= reserve;
        }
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
