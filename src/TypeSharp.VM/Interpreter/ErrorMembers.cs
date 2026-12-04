using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

// RT-12: the built-in Error family as runtime objects. `name`, `stack` and an
// absent `message` are read through a fallback (never stored), so own keys,
// Object.keys and JSON.stringify only see what a script really assigned.
// `message` and `cause` are own but non-enumerable (see NativeObjectKeys.IsHiddenKey).
internal static class ErrorMembers
{
    // `super(message, options)` of a class whose base is the builtin Error.
    internal const string InitName = "Error::<init>";
    internal const string LaneKeyPrefix = "\u0001TSNET.GC15/";

    internal static bool IsBuiltinName(string name) => name is "Error" or "TypeError" or "RangeError" or
        "SyntaxError" or "URIError" or "EvalError" or "ReferenceError";

    // The nearest builtin ancestor of the object's class ("Error", "TypeError", ...),
    // or null when the object is not part of the Error lineage.
    internal static string? BuiltinAncestor(TsObject obj) =>
        obj.ErrorBase ?? (IsBuiltinName(obj.TypeName) ? obj.TypeName
            : obj.TypeName.StartsWith(LaneKeyPrefix, StringComparison.Ordinal) ? "Error" : null);

    internal static bool IsErrorObject(TsObject obj) => BuiltinAncestor(obj) != null;

    internal static bool IsHiddenKey(TsObject owner, string key) =>
        key is "message" or "cause" && IsErrorObject(owner);

    // Own field, else the Error-lineage fallback, else undefined.
    internal static TsValue ReadField(TsObject obj, string name)
    {
        if (obj.Fields.TryGetValue(name, out var own)) return own;
        if (name is not ("name" or "message" or "stack") || BuiltinAncestor(obj) is not { } ancestor)
            return TsValue.Void;
        return name switch
        {
            "name" => TsValue.FromString(ancestor),
            "message" => TsValue.FromString(""),
            _ => TsValue.FromString(Display(obj, ancestor)),
        };
    }

    // "Name: message", only "Name" when the message is empty (Error.prototype.toString).
    internal static string Display(TsObject obj, string? ancestor = null)
    {
        // RT-85: a name or message may lead back to its own error, which would recurse until the CLR stack ends.
        var shown = _shown ??= [];
        if (shown.Count >= MaxNestedErrors || shown.Contains(obj)) return "";
        shown.Add(obj);
        try { return Format(obj, ancestor); }
        finally { shown.RemoveAt(shown.Count - 1); }
    }

    private const int MaxNestedErrors = 32;

    [ThreadStatic] private static List<TsObject>? _shown;

    private static string Format(TsObject obj, string? ancestor)
    {
        ancestor ??= BuiltinAncestor(obj) ?? "Error";
        string name = obj.Fields.TryGetValue("name", out var n) && n is not TsVoid ? TextOf(n) : ancestor;
        string message = obj.Fields.TryGetValue("message", out var m) && m is not TsVoid ? TextOf(m) : "";
        if (name.Length == 0) return message;
        return message.Length == 0 ? name : name + ": " + message;
    }

    private static string TextOf(TsValue value) => value is TsStringValue s
        ? s.Value : ((TsStringValue)NativeString.ConvertValue([value])).Value;

    // Shared by `new Error(message, options)` and the synthetic `super(message, options)`:
    // an undefined message stays absent, anything else is coerced to text; a `cause` own
    // property of the options object is kept.
    internal static void Init(TsObject target, TsValue message, TsValue options)
    {
        if (message is not TsVoid)
            target.SetField("message", TsValue.FromString(TextOf(message)));
        if (options is TsObjectValue o && o.Value.Fields.TryGetValue("cause", out var cause))
            target.SetField("cause", cause);
    }

    internal static TsValue InitBuiltin(TsValue[] args)
    {
        if (args.Length > 0 && args[0] is TsObjectValue self)
            Init(self.Value, args.Length > 1 ? args[1] : TsValue.Void, args.Length > 2 ? args[2] : TsValue.Void);
        return TsValue.Void;
    }
}
