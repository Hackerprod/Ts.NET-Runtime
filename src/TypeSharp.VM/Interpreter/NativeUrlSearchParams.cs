using System.Text;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// WHATWG URLSearchParams. State lives in a hidden slot of a TsObject (like Date);
// members are receiver-first kernels named "URLSearchParams::<member>".
internal static class NativeUrlSearchParams
{
    internal const string TypeName = "URLSearchParams";
    // "<native>" keeps builtin member operands apart from methods of a user class with the same name.
    internal const string Prefix = "URLSearchParams::<native>";
    internal const string ForEach = Prefix + "forEach";
    private const long PairOverhead = 64;
    private const long MaxPairs = 1 << 24;

    internal static readonly string[] Members =
        ["append", "delete", "get", "getAll", "has", "set", "sort", "toString", "forEach", "keys", "values", "entries"];

    internal sealed class State
    {
        public readonly List<KeyValuePair<string, string>> Pairs = new();
    }

    internal static bool IsName(string name) => name.StartsWith(Prefix, StringComparison.Ordinal);

    private static TsThrownException TypeError(string message) => Builtins.ArrayScriptError("TypeError", message);

    internal static State RequireState(TsValue[] args) =>
        args.Length > 0 && args[0] is TsObjectValue { Value.NativeUrlSearchParams: { } state }
            ? state : throw TypeError("Illegal invocation");

    internal static TsValue ReadProperty(TsObjectValue receiver, string field, State state) =>
        field == "size" ? TsValue.FromInt32(state.Pairs.Count) : receiver.Value.GetField(field);

    // ---- construction ----
    internal static TsValue Construct(TsValue[] args, ExecutionContext ctx)
    {
        var obj = ctx.Heap.AllocateObject(TypeName);
        var state = new State();
        obj.NativeUrlSearchParams = state;
        var init = args.Length > 0 ? args[0] : TsValue.Void;
        switch (init)
        {
            case TsVoid:
                break;
            case TsObjectValue { Value.NativeUrlSearchParams: { } other }:
                foreach (var pair in other.Pairs) Add(ctx, state, pair.Key, pair.Value);
                break;
            case TsMapValue mapValue:
            {
                var map = mapValue.Value;
                var cursor = map.BeginForEach();
                try
                {
                    while (map.TryReadForEachEntry(cursor, out var entry))
                        Add(ctx, state, NativeUri.ToText(entry.Key), NativeUri.ToText(entry.Value));
                }
                finally { map.EndForEach(cursor); }
                break;
            }
            case TsArrayValue array:
                for (int i = 0; i < array.Value.Count; i++)
                {
                    if (array.Value.Get(i) is not TsArrayValue { Value.Count: 2 } entry)
                        throw TypeError("Each query pair must be an iterable [name, value] tuple");
                    Add(ctx, state, NativeUri.ToText(entry.Value.Get(0)), NativeUri.ToText(entry.Value.Get(1)));
                }
                break;
            case TsObjectValue record when record.Value.NativeDateTimestamp is null:
                foreach (var key in OrderedKeys(record.Value))
                    Add(ctx, state, key, NativeUri.ToText(record.Value.Fields[key]));
                break;
            default:
                ParseInto(ctx, state, NativeUri.ToText(init));
                break;
        }
        return new TsObjectValue(obj);
    }

    // Integer-like keys ascending first, then insertion order.
    private static IEnumerable<string> OrderedKeys(TsObject o)
    {
        var ints = new List<(uint, string)>();
        var rest = new List<string>();
        foreach (var key in o.Fields.Keys)
        {
            if (uint.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
                && n != uint.MaxValue && n.ToString(System.Globalization.CultureInfo.InvariantCulture) == key) ints.Add((n, key));
            else rest.Add(key);
        }
        ints.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return ints.Select(i => i.Item2).Concat(rest);
    }

    private static void Add(ExecutionContext? ctx, State state, string name, string value)
    {
        if (ctx is not null)
        {
            long bytes = PairOverhead + 2L * (name.Length + value.Length);
            long limit = Math.Min(ctx.Heap.MaxBytes, ctx.Limits.MaximumMemoryBytes);
            if (state.Pairs.Count >= MaxPairs || ctx.Heap.LogicalBytes + bytes > limit)
                throw Builtins.ScriptRangeError("URLSearchParams allocation exceeds the memory limit");
            ctx.Heap.AccountNativeBytes(bytes);
        }
        state.Pairs.Add(new(name, value));
    }

    // ---- parsing (application/x-www-form-urlencoded, lossy UTF-8) ----
    private static void ParseInto(ExecutionContext? ctx, State state, string input)
    {
        if (input.Length > 0 && input[0] == '?') input = input.Substring(1);
        int start = 0;
        while (start <= input.Length)
        {
            int amp = input.IndexOf('&', start);
            int end = amp < 0 ? input.Length : amp;
            if (end > start)
            {
                int eq = input.IndexOf('=', start, end - start);
                string name = eq < 0 ? input.Substring(start, end - start) : input.Substring(start, eq - start);
                string value = eq < 0 ? "" : input.Substring(eq + 1, end - eq - 1);
                Add(ctx, state, DecodeForm(name), DecodeForm(value));
            }
            if (amp < 0) break;
            start = amp + 1;
        }
    }

    private static int Hex(char c) =>
        c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;

    internal static string DecodeForm(string s)
    {
        if (s.IndexOfAny(['+', '%']) < 0 && IsWellFormed(s)) return s;
        var bytes = new List<byte>(s.Length);
        Span<byte> buf = stackalloc byte[4];
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '+') bytes.Add((byte)' ');
            else if (c == '%' && i + 2 < s.Length && Hex(s[i + 1]) >= 0 && Hex(s[i + 2]) >= 0)
            {
                bytes.Add((byte)(Hex(s[i + 1]) * 16 + Hex(s[i + 2])));
                i += 2;
            }
            else
            {
                Rune rune;
                if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                    rune = new Rune(c, s[++i]);
                else if (char.IsSurrogate(c)) rune = Rune.ReplacementChar;
                else rune = new Rune(c);
                int n = rune.EncodeToUtf8(buf);
                for (int k = 0; k < n; k++) bytes.Add(buf[k]);
            }
        }
        return Encoding.UTF8.GetString(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bytes));
    }

    private static bool IsWellFormed(string s)
    {
        foreach (var _ in s.EnumerateRunes()) { }
        return !s.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF');
    }

    // ---- serialization ----
    internal static string Serialize(State state)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < state.Pairs.Count; i++)
        {
            if (i > 0) sb.Append('&');
            EncodeForm(sb, state.Pairs[i].Key);
            sb.Append('=');
            EncodeForm(sb, state.Pairs[i].Value);
        }
        return sb.ToString();
    }

    private static void EncodeForm(StringBuilder sb, string s)
    {
        Span<byte> buf = stackalloc byte[4];
        foreach (Rune rune in s.EnumerateRunes()) // lone surrogates enumerate as U+FFFD
        {
            if (rune.Value < 0x80)
            {
                char c = (char)rune.Value;
                if (char.IsAsciiLetterOrDigit(c) || c is '*' or '-' or '.' or '_') { sb.Append(c); continue; }
                if (c == ' ') { sb.Append('+'); continue; }
            }
            int n = rune.EncodeToUtf8(buf);
            for (int k = 0; k < n; k++) sb.Append('%').Append("0123456789ABCDEF"[buf[k] >> 4]).Append("0123456789ABCDEF"[buf[k] & 15]);
        }
    }

    // ---- member kernels (args[0] = receiver) ----
    private static string Arg(TsValue[] args, int index, string what)
    {
        if (index >= args.Length) throw TypeError($"The \"{what}\" argument must be specified");
        return NativeUri.ToText(args[index]);
    }

    private static bool HasOptional(TsValue[] args, int index) => args.Length > index && args[index] is not TsVoid;

    private static TsValue Strings(IEnumerable<string> items)
    {
        var array = new TsArray();
        foreach (var item in items) array.Add(TsValue.FromString(item));
        return new TsArrayValue(array);
    }

    internal static TsValue Invoke(string name, TsValue[] args, ExecutionContext? ctx)
    {
        var state = RequireState(args);
        var pairs = state.Pairs;
        switch (name.Substring(Prefix.Length))
        {
            case "append":
                Add(ctx, state, Arg(args, 1, "name"), Arg(args, 2, "value"));
                return TsValue.Void;
            case "delete":
            {
                string n = Arg(args, 1, "name");
                if (HasOptional(args, 2)) { string v = NativeUri.ToText(args[2]); pairs.RemoveAll(p => p.Key == n && p.Value == v); }
                else pairs.RemoveAll(p => p.Key == n);
                return TsValue.Void;
            }
            case "get":
            {
                string n = Arg(args, 1, "name");
                foreach (var p in pairs) if (p.Key == n) return TsValue.FromString(p.Value);
                return TsValue.Null;
            }
            case "getAll":
            {
                string n = Arg(args, 1, "name");
                return Strings(pairs.Where(p => p.Key == n).Select(p => p.Value));
            }
            case "has":
            {
                string n = Arg(args, 1, "name");
                if (HasOptional(args, 2)) { string v = NativeUri.ToText(args[2]); return new TsBoolValue(pairs.Any(p => p.Key == n && p.Value == v)); }
                return new TsBoolValue(pairs.Any(p => p.Key == n));
            }
            case "set":
            {
                string n = Arg(args, 1, "name"), v = Arg(args, 2, "value");
                int first = pairs.FindIndex(p => p.Key == n);
                if (first < 0) { Add(ctx, state, n, v); return TsValue.Void; }
                pairs[first] = new(n, v);
                for (int i = pairs.Count - 1; i > first; i--) if (pairs[i].Key == n) pairs.RemoveAt(i);
                return TsValue.Void;
            }
            case "sort":
            {
                var sorted = pairs.OrderBy(p => p.Key, StringComparer.Ordinal).ToList(); // stable
                pairs.Clear();
                pairs.AddRange(sorted);
                return TsValue.Void;
            }
            case "toString":
            {
                string text = Serialize(state);
                if (ctx is not null && ctx.Heap.LogicalBytes + 2L * text.Length > Math.Min(ctx.Heap.MaxBytes, ctx.Limits.MaximumMemoryBytes))
                    throw Builtins.ScriptRangeError("URLSearchParams result exceeds the memory limit");
                return TsValue.FromString(text);
            }
            case "keys": return Strings(pairs.Select(p => p.Key));
            case "values": return Strings(pairs.Select(p => p.Value));
            case "entries": return Entries(state);
            default:
                throw new InvalidOperationException($"Unregistered URLSearchParams method '{name}'");
        }
    }

    internal static TsValue Entries(State state)
    {
        var result = new TsArray();
        foreach (var p in state.Pairs)
        {
            var pair = new TsArray(2);
            pair.Add(TsValue.FromString(p.Key));
            pair.Add(TsValue.FromString(p.Value));
            result.Add(new TsArrayValue(pair));
        }
        return new TsArrayValue(result);
    }
}
