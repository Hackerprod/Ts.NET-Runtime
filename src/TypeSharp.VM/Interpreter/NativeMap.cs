using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Interpreter;

internal static class NativeMap
{
    internal const string ReadonlySizeMessage = "Cannot assign to readonly Map.size";

    internal const string IsReceiver = "Map::<is-receiver>";
    internal const string IsErasedMember = "Map::<is-erased-member>";
    internal const string ReadErasedMember = "Map::<read-erased-member>";
    internal const string WriteErasedMember = "Map::<write-erased-member>";
    internal const string DeleteErasedMember = "Map::<delete-erased-member>";
    internal const string InvokeMemberReference = "Map::<invoke-member-reference>";

    private static readonly Dictionary<string, TsFunctionValue> References = new(StringComparer.Ordinal)
    {
        ["set"] = new("Map::set"), ["get"] = new("Map::get"), ["has"] = new("Map::has"),
        ["delete"] = new("Map::delete"), ["clear"] = new("Map::clear"), ["keys"] = new("Map::keys"),
        ["values"] = new("Map::values"), ["entries"] = new("Map::entries"), ["forEach"] = new("Map::forEach"),
    };

    private static TsFunctionValue? FindBareReference(string name) => References.GetValueOrDefault(name);

    internal static TsFunctionValue? GetReference(string qualifiedName) =>
        qualifiedName.StartsWith("Map::", StringComparison.Ordinal)
            ? FindBareReference(qualifiedName[5..]) : null;

    internal static bool IsMethod(string name) => GetReference(name) is not null;

    internal static bool IsIntrinsicReference(TsValue callable) =>
        callable is TsFunctionValue fn && ReferenceEquals(GetReference(fn.FunctionName), fn);

    internal static bool TryGetOwn(TsMapValue map, string name, out TsValue value)
    {
        if (map.Value.OwnProperties is { } properties && properties.TryGetValue(name, out var own))
        {
            value = own;
            return true;
        }
        value = TsValue.Void;
        return false;
    }

    internal static bool TryReadMember(TsMapValue map, string name, out TsValue value)
    {
        if (TryGetOwn(map, name, out value)) return true;
        if (FindBareReference(name) is not { } reference) return false;
        value = reference;
        return true;
    }

    internal static bool HasProperty(TsMapValue map, string name) =>
        name == "size" || TryReadMember(map, name, out _);

    internal static TsValue ReadProperty(TsMapValue map, string name) =>
        name == "size" ? TsValue.FromFloat64(map.Value.Count)
            : TryReadMember(map, name, out var value) ? value : TsValue.Void;

    internal static void WriteProperty(TsMapValue map, string name, TsValue value)
    {
        if (name == "size") throw TypeError(ReadonlySizeMessage);
        map.Value.SetOwnProperty(name, value);
    }

    internal static void DeleteProperty(TsMapValue map, string name) => map.Value.OwnProperties?.Remove(name);

    internal static bool IsErasedSelector(TsValue receiver, TsValue key) =>
        receiver is TsMapValue && key is TsStringValue text && FindBareReference(text.Value) is not null;

    internal static (TsMapValue Map, string Name) RequireErasedSelector(TsValue receiver, TsValue key) =>
        IsErasedSelector(receiver, key) ? ((TsMapValue)receiver, ((TsStringValue)key).Value)
            : throw new InvalidOperationException("Expected a native Map member selector");

    internal static TsMapValue RequireReceiver(TsValue[] args) =>
        args.Length > 0 && args[0] is TsMapValue map
            ? map
            : throw TypeError("Receiver is not a Map");

    internal static TsValue ArgOrVoid(TsValue[] args, int index) =>
        index < args.Length ? args[index] : TsValue.Void;

    internal static bool IsSizeKey(TsValue key) => key is TsStringValue { Value: "size" };

    internal static TsThrownException TypeError(string message)
    {
        var error = new TsObject("TypeError");
        error.SetField("name", TsValue.FromString("TypeError"));
        error.SetField("message", TsValue.FromString(message));
        return new TsThrownException(TsValue.FromObject(error));
    }
}
