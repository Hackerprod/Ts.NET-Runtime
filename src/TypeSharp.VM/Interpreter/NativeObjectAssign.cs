using System.Globalization;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// Object.assign / hasOwn / fromEntries on top of the shared enumeration core.
internal static partial class NativeObjectKeys
{
    // Property keys are primitives only; an object key would run user conversion code.
    private static string KeyOf(TsValue key, string function) => key switch
    {
        TsObjectValue or TsArrayValue or TsMapValue or TsSetValue or TsFunctionValue or TsRegexValue or
            TsUint8ArrayValue or TsPromiseValue or TsGeneratorValue => throw Unsupported(function),
        _ => Interpreter.ToPropertyKey(key)
    };

    private static bool IsTrackedFor(TsObject target, ExecutionContext context) =>
        target.OrdinaryObjectKeys is { } view && view.IsCurrent(context);

    // `targetSetter` (RT-87) runs a setter of the target's class for a key and reports whether it did.
    internal static TsValue InvokeAssign(TsValue[] args, ExecutionContext context,
        Func<string, TsValue, bool>? targetSetter = null)
    {
        context.CheckCancellation();
        if (args.Length == 0 || args[0] is TsNull or TsVoid) throw NullOrUndefined();
        if (args[0] is not TsObjectValue targetValue || !IsPlainFieldsObject(targetValue.Value))
            throw Unsupported("assign");
        var target = targetValue.Value;

        for (int s = 1; s < args.Length; s++)
        {
            if (args[s] is TsNull or TsVoid) continue;
            var source = Classify(args[s], context, "assign");
            int count = source.Count;
            if (count == 0) continue;
            if (count > Array.MaxLength) throw Limit("assign");

            long scratch = source.IsKeyed ? checked(32L + count * 32L) : 0;
            CheckSpace(context, scratch, "assign");
            context.PendingNativeStringBytes += scratch;
            try
            {
                Debit(context, checked(count + (scratch == 0 ? 0 : count))); // CLR zeroing
                if (source.IsKeyed)
                {
                    // Snapshot first: a source that is also the target is read once, then written.
                    Key[] keys = CollectKeys(source, context, withValues: true);
                    Sort(keys, context);
                    foreach (var key in keys)
                        Store(target, key.Text, key.Value ?? TsValue.Void, context, targetSetter);
                }
                else
                {
                    for (int i = 0; i < source.Span; i++)
                    {
                        Debit(context, 1);
                        if (source.Array != null && source.Array.IsHole(i)) continue;
                        TsValue item = source.Array != null
                            ? source.Array.Get(i)
                            : TsValue.FromString(source.Text![i].ToString());
                        Store(target, i.ToString(CultureInfo.InvariantCulture), item, context, targetSetter);
                    }
                }
            }
            finally
            {
                context.PendingNativeStringBytes -= scratch;
            }
        }
        return args[0];
    }

    private static void Store(TsObject target, string key, TsValue value, ExecutionContext context,
        Func<string, TsValue, bool>? targetSetter)
    {
        // A tracked target debits its own hash work inside SetField.
        if (!IsTrackedFor(target, context)) Debit(context, 1L + key.Length);
        else Debit(context, 1);
        if (targetSetter?.Invoke(key, value) != true)
            target.SetField(key, value, context);
    }

    internal static TsValue InvokeHasOwn(TsValue[] args, ExecutionContext context)
    {
        context.CheckCancellation();
        if (args.Length == 0 || args[0] is TsNull or TsVoid) throw NullOrUndefined();
        string key = KeyOf(args.Length > 1 ? args[1] : TsValue.Void, "hasOwn");
        Debit(context, 1L + key.Length);
        return TsValue.FromBool(HasOwn(args[0], key));
    }

    // Own property presence, including the `undefined`-valued kind.
    private static bool HasOwn(TsValue value, string key)
    {
        switch (value)
        {
            case TsObjectValue obj:
            {
                var o = obj.Value;
                if (o.NativeStringBacking is { } backing && IsStringOwn(backing.Value, key)) return true;
                return !IsHiddenKey(o, key) && o.Fields.ContainsKey(key);
            }
            case TsArrayValue array:
                if (key == "length") return true;
                uint index = CanonicalIndex(key);
                return index != uint.MaxValue && index < (uint)array.Value.Count && !array.Value.IsHole((int)index);
            case TsStringValue text:
                return IsStringOwn(text.Value, key);
            case TsUint8ArrayValue bytes:
            {
                uint at = CanonicalIndex(key);
                return at != uint.MaxValue && at < (uint)bytes.Length;
            }
            default:
                return false;
        }
    }

    private static bool IsStringOwn(string text, string key)
    {
        if (key == "length") return true;
        uint index = CanonicalIndex(key);
        return index != uint.MaxValue && index < (uint)text.Length;
    }

    internal static TsValue InvokeFromEntries(TsValue[] args, ExecutionContext context)
    {
        context.CheckCancellation();
        if (args.Length == 0 || args[0] is TsNull or TsVoid) throw NullOrUndefined();

        int count;
        TsArray? array = null;
        TsMap? map = null;
        switch (args[0])
        {
            case TsArrayValue items when items.Value.IsLiveOrdinaryArray(context.Heap):
                array = items.Value;
                count = array.Count;
                break;
            case TsMapValue entries:
                map = entries.Value;
                count = map.Count;
                break;
            default:
                throw Unsupported("fromEntries");
        }
        if (count > Array.MaxLength) throw Limit("fromEntries");

        // Object (128) and its ordered-key view (80 + 48 per distinct key, at most `count`).
        long reserve = checked(128L + 80L + count * 48L);
        CheckSpace(context, reserve, "fromEntries");
        context.PendingNativeStringBytes += reserve;
        try
        {
            Debit(context, checked(1L + count));
            var result = context.Heap.AllocateObject("Object");
            result.AttachOrdinaryObjectKeys(context); // natives run only in images that select the ordered view
            for (int i = 0; i < count; i++)
            {
                Debit(context, 2);
                TsValue key, value;
                if (map != null)
                {
                    var entry = map.GetEntryAt(i);
                    key = entry.Key;
                    value = entry.Value;
                }
                else
                {
                    if (array!.IsHole(i)) throw EntryError(TsValue.Void);
                    var item = array.Get(i);
                    if (item is not TsArrayValue pair) throw EntryError(item);
                    key = pair.Value.Get(0);
                    value = pair.Value.Get(1);
                }
                string text = KeyOf(key, "fromEntries");
                Debit(context, 1L + text.Length);
                result.SetField(text, value, context);
            }
            context.CheckCancellation();
            return TsValue.FromObject(result);
        }
        finally
        {
            context.PendingNativeStringBytes -= reserve;
        }
    }

    private static TsThrownException EntryError(TsValue item) =>
        Builtins.ArrayScriptError("TypeError", $"Iterator value {(item is TsStringValue s ? s.Value : item.ToString())} is not an entry object");
}

internal static partial class NativeObjectKeys
{
    // Own visible keys of an ordinary object in JS order (array indices ascending, then the
    // rest in insertion order) for spread and rest. Unlike keys/values/entries this never
    // refuses: an untracked object that lost a key keeps the best-effort Fields order it had.
    internal static List<string> OrderedOwnKeys(TsObject owner, ExecutionContext context)
    {
        var names = new List<string>(owner.Fields.Count);
        if (owner.OrdinaryObjectKeys is { } view && view.IsCurrent(context) && view.Count == owner.Fields.Count)
        {
            for (var node = view.First; node != null; node = node.Next)
                names.Add(node.Text);
        }
        else
        {
            foreach (var field in owner.Fields)
                if (!IsHiddenKey(owner, field.Key)) names.Add(field.Key);
        }

        bool anyIndex = false;
        foreach (var name in names)
            if (CanonicalIndex(name) != uint.MaxValue) { anyIndex = true; break; }
        if (!anyIndex) return names;

        var indexed = new List<(uint Index, string Name)>();
        var rest = new List<string>(names.Count);
        foreach (var name in names)
        {
            uint index = CanonicalIndex(name);
            if (index != uint.MaxValue) indexed.Add((index, name)); else rest.Add(name);
        }
        indexed.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        var ordered = new List<string>(names.Count);
        foreach (var entry in indexed) ordered.Add(entry.Name);
        ordered.AddRange(rest);
        return ordered;
    }
}
