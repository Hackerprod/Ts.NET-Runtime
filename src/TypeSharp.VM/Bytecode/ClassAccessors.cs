using System.Collections.Concurrent;
using TypeSharp.IR;

namespace TypeSharp.VM.Bytecode;

// Function ordinals of one instance accessor; -1 for the missing half.
internal readonly record struct AccessorPair(int Getter, int Setter);

// RT-87: the instance accessors of the classes of one image, derived from the marked
// "Class::get:name" / "Class::set:name" functions and the class lineage table.
internal sealed class ClassAccessors
{
    private readonly BytecodeModule _module;
    private readonly Dictionary<string, Dictionary<string, AccessorPair>> _own = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Dictionary<string, AccessorPair>?> _merged = new(StringComparer.Ordinal);

    internal ClassAccessors(BytecodeModule module)
    {
        _module = module;
        for (int i = 0; i < module.Functions.Length; i++)
        {
            var function = module.Functions[i];
            if (Array.IndexOf(function.StringConstants, AccessorOperand.Dispatched) < 0)
                continue;
            var name = function.Name;
            int at = name.IndexOf("::get:", StringComparison.Ordinal);
            bool getter = at >= 0;
            if (!getter)
                at = name.IndexOf("::set:", StringComparison.Ordinal);
            if (at <= 0 || at + 6 >= name.Length || function.ParameterCount < 1)
                continue;
            var owner = name[..at];
            var key = name[(at + 6)..];
            if (!_own.TryGetValue(owner, out var map))
                _own.Add(owner, map = new(StringComparer.Ordinal));
            var pair = map.GetValueOrDefault(key, new(-1, -1));
            map[key] = getter ? pair with { Getter = i } : pair with { Setter = i };
        }
    }

    internal bool Any => _own.Count != 0;

    // Null when neither the class nor an ancestor declares a dispatched accessor.
    internal Dictionary<string, AccessorPair>? For(string typeName) =>
        _own.Count == 0 ? null : _merged.GetOrAdd(typeName, Merge);

    internal bool TryFind(string typeName, string key, out AccessorPair pair)
    {
        if (For(typeName) is { } map)
            return map.TryGetValue(key, out pair);
        pair = default;
        return false;
    }

    private Dictionary<string, AccessorPair>? Merge(string typeName)
    {
        Dictionary<string, AccessorPair>? result = null;
        var current = typeName;
        int rows = _module.ClassLineage?.Rows.Count ?? 0;
        for (int steps = 0; current.Length != 0 && steps <= rows; steps++)
        {
            if (_own.TryGetValue(current, out var map))
            {
                result ??= new(StringComparer.Ordinal);
                foreach (var entry in map)
                    result.TryAdd(entry.Key, entry.Value); // the nearest class supplies the whole pair
            }
            current = _module.ClassLineage?.BaseOf(current) ?? "";
        }
        return result;
    }
}
