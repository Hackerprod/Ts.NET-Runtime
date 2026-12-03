using System.Collections.Concurrent;
using TypeSharp.IR;

namespace TypeSharp.VM.Bytecode;

// Function ordinals of one instance accessor; -1 for the missing half.
internal readonly record struct AccessorPair(int Getter, int Setter);

// An accessor function some subclass redeclares: the declaring class, the key and which half.
internal sealed record VirtualAccessor(string Owner, string Key, bool Getter);

// RT-87: the instance accessors of the classes of one image, derived from the marked
// "Class::get:name" / "Class::set:name" functions and the class lineage table.
internal sealed class ClassAccessors
{
    private readonly BytecodeModule _module;
    private readonly Dictionary<string, Dictionary<string, AccessorPair>> _own = new(StringComparer.Ordinal);
    // Names several modules declare with accessors of their own: one name, different classes.
    private readonly HashSet<string> _shared = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Dictionary<string, AccessorPair>?> _merged = new(StringComparer.Ordinal);

    internal ClassAccessors(BytecodeModule module)
    {
        _module = module;
        for (int i = 0; i < module.Functions.Length; i++)
        {
            var function = module.Functions[i];
            var name = function.Name;
            if (Array.IndexOf(function.StringConstants, AccessorOperand.Dispatched) < 0)
            {
                if (name.Contains("::get:", StringComparison.Ordinal) || name.Contains("::set:", StringComparison.Ordinal))
                    foreach (var constant in function.StringConstants)
                        if (constant.StartsWith(AccessorOperand.SharedPrefix, StringComparison.Ordinal))
                            _shared.Add(constant[AccessorOperand.SharedPrefix.Length..]);
                continue;
            }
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
        Overridden = FindOverridden();
    }

    // Indexed by function ordinal, or null when no accessor of the image is redeclared below its
    // class. A call that names such a function (a typed access) runs the receiver's pair instead.
    internal VirtualAccessor?[]? Overridden { get; }

    private VirtualAccessor?[]? FindOverridden()
    {
        if (_module.ClassLineage is not { } lineage)
            return null;
        VirtualAccessor?[]? table = null;
        foreach (var (type, map) in _own)
        {
            var parent = lineage.BaseOf(type);
            for (int steps = 0; parent.Length != 0 && steps <= lineage.Rows.Count; steps++, parent = lineage.BaseOf(parent))
            {
                if (!_own.TryGetValue(parent, out var inherited))
                    continue;
                foreach (var key in map.Keys)
                {
                    if (!inherited.TryGetValue(key, out var pair))
                        continue;
                    table ??= new VirtualAccessor?[_module.Functions.Length];
                    if (pair.Getter >= 0)
                        table[pair.Getter] = new(parent, key, true);
                    if (pair.Setter >= 0)
                        table[pair.Setter] = new(parent, key, false);
                }
            }
        }
        return table;
    }

    // True when `receiver` is an instance of a subclass that selects another function for the
    // accessor; `target` is then that ordinal, or -1 when the subclass pair lacks this half.
    internal bool TryOverride(VirtualAccessor accessor, int ordinal, Memory.TsValue receiver, out int target)
    {
        target = ordinal;
        if (receiver is not Memory.TsObjectValue { Value: { HasClassAccessors: true } obj } || obj.TypeName == accessor.Owner ||
            !_module.ClassLineage!.IsAssignable(obj.TypeName, accessor.Owner) ||
            !TryFind(obj.TypeName, accessor.Key, out var pair))
            return false;
        target = accessor.Getter ? pair.Getter : pair.Setter;
        return target != ordinal;
    }

    // The accessor marks of an image, one entry per marked function. A recompilation that changes
    // them (a class name stops or starts being shared) changes what the table does with the image.
    internal static HashSet<(string Function, string Mark)> Marks(BytecodeModule module)
    {
        var marks = new HashSet<(string, string)>();
        foreach (var function in module.Functions)
            if (function.Name.Contains("::get:", StringComparison.Ordinal) ||
                function.Name.Contains("::set:", StringComparison.Ordinal))
                foreach (var constant in function.StringConstants)
                    if (constant == AccessorOperand.Dispatched ||
                        constant.StartsWith(AccessorOperand.SharedPrefix, StringComparison.Ordinal))
                        marks.Add((function.Name, constant));
        return marks;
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
        for (int steps = 0; current.Length != 0 && steps <= rows && !_shared.Contains(current); steps++)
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
