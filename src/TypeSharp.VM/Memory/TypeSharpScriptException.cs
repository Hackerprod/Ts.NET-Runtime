using System.Globalization;

namespace TypeSharp.VM.Memory;

/// <summary>
/// An uncaught script throw that crossed into the host. It is still an
/// <see cref="InvalidOperationException"/> with exactly the message earlier
/// versions produced; the original <see cref="TsThrownException"/> is the inner
/// exception. The name, message and fields are an immutable snapshot taken at
/// the throw site, so nothing here keeps the finished execution alive.
/// </summary>
public sealed class TypeSharpScriptException : InvalidOperationException
{
    private const int MaxDepth = 6;
    private const int MaxNodes = 1024;

    /// <summary>Runtime class of a thrown object (for example "Error", "TypeError"); null for a thrown primitive.</summary>
    public string? ScriptClassName { get; }

    /// <summary>The thrown object's <c>name</c> (own, else the nearest builtin Error ancestor), or null when it is not a string.</summary>
    public string? Name { get; }

    /// <summary>The thrown object's own string <c>message</c> field, or the thrown string itself; null otherwise.</summary>
    public string? ScriptMessage { get; }

    /// <summary>Own fields of a thrown object, in enumeration order, as CLR primitives, <c>Dictionary&lt;string, object?&gt;</c> and <c>object?[]</c>. Empty for a thrown primitive.</summary>
    public IReadOnlyDictionary<string, object?> Fields { get; }

    /// <summary>The thrown primitive as a CLR value (string, bool, numbers, null); null for objects.</summary>
    public object? ThrownPrimitive { get; }

    private TypeSharpScriptException(string message, TsThrownException inner, string? className, string? name,
        string? scriptMessage, IReadOnlyDictionary<string, object?> fields, object? primitive)
        : base(message, inner)
    {
        ScriptClassName = className;
        Name = name;
        ScriptMessage = scriptMessage;
        Fields = fields;
        ThrownPrimitive = primitive;
    }

    internal static TypeSharpScriptException From(TsThrownException thrown)
    {
        string? className = null, name = null, scriptMessage = null;
        object? primitive = null;
        IReadOnlyDictionary<string, object?> fields = new Dictionary<string, object?>();
        switch (thrown.Value)
        {
            case TsObjectValue obj:
                className = obj.Value.TypeName;
                // Through the Error-family fallback: a subclass reports its nearest builtin
                // ancestor ("Error", "TypeError", ...) unless a script assigned its own name.
                name = (TypeSharp.VM.Interpreter.ErrorMembers.ReadField(obj.Value, "name") as TsStringValue)?.Value;
                scriptMessage = (TypeSharp.VM.Interpreter.ErrorMembers.ReadField(obj.Value, "message") as TsStringValue)?.Value;
                int budget = MaxNodes;
                fields = SnapshotFields(obj.Value, 0, ref budget);
                break;
            case TsStringValue text:
                scriptMessage = text.Value;
                primitive = text.Value;
                break;
            default:
                { int primitiveBudget = MaxNodes; primitive = SnapshotValue(thrown.Value, 0, ref primitiveBudget); }
                break;
        }
        return new TypeSharpScriptException(thrown.Message, thrown, className, name, scriptMessage, fields, primitive);
    }

    private static Dictionary<string, object?> SnapshotFields(TsObject obj, int depth, ref int budget)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in obj.Fields)
        {
            if (field.Key.StartsWith("\uE000private:", StringComparison.Ordinal)) continue;
            if (--budget < 0) break;
            result[field.Key] = SnapshotValue(field.Value, depth + 1, ref budget);
        }
        return result;
    }

    private static object? SnapshotValue(TsValue value, int depth, ref int budget)
    {
        switch (value)
        {
            case TsNull or TsVoid: return null;
            case TsUint8ArrayValue bytes: return bytes.DiagnosticText();
            case TsObjectValue o:
                return depth >= MaxDepth ? o.Value.ToString() : SnapshotFields(o.Value, depth, ref budget);
            case TsArrayValue a:
            {
                if (depth >= MaxDepth) return "[object Array]";
                var items = new object?[a.Value.Count];
                for (int i = 0; i < items.Length; i++)
                {
                    if (--budget < 0) break;
                    items[i] = SnapshotValue(a.Value.Get(i), depth + 1, ref budget);
                }
                return items;
            }
            default:
                return value.RawValue is string or bool or int or long or ulong or float or double or decimal
                    or System.Numerics.BigInteger ? value.RawValue : Convert.ToString(value.ToString(), CultureInfo.InvariantCulture);
        }
    }
}
