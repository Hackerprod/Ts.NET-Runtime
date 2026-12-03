using System.Collections.Concurrent;
using TypeSharp.VM.Interpreter;

namespace TypeSharp.VM.Bytecode;

// RT-12c: class name -> base class name, keyed by the same link names that
// `TsObject.TypeName` carries (NewObject operands). Base is "" for a class that
// extends nothing. Serialized as the bytecode v20 section; merged by the linker.
internal readonly record struct ClassBaseRow(string Name, string Base);

internal sealed class ClassLineage
{
    internal const int MaxRows = 65536;
    internal const int MaxNameBytes = 1024;

    private readonly Dictionary<string, string> _bases = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string?> _errorBases = new(StringComparer.Ordinal);

    internal IReadOnlyList<ClassBaseRow> Rows { get; }
    internal string BaseOf(string name) => _bases.GetValueOrDefault(name, "");

    internal ClassLineage(IEnumerable<ClassBaseRow> rows)
    {
        var list = new List<ClassBaseRow>();
        foreach (var row in rows)
        {
            if (_bases.TryGetValue(row.Name, out var existing))
            {
                if (existing != row.Base)
                    throw new BytecodeVerificationException(
                        $"Class '{row.Name}' has two different base classes in the linked modules");
                continue;
            }
            _bases.Add(row.Name, row.Base);
            list.Add(row);
        }
        Rows = list;
    }

    internal static ClassLineage Merge(IEnumerable<ClassLineage> tables) =>
        new(tables.SelectMany(table => table.Rows));

    internal void Verify()
    {
        if (Rows.Count > MaxRows)
            throw new BytecodeVerificationException("Too many class lineage rows");
        foreach (var row in Rows)
        {
            if (row.Name.Length == 0 || System.Text.Encoding.UTF8.GetByteCount(row.Name) > MaxNameBytes ||
                System.Text.Encoding.UTF8.GetByteCount(row.Base) > MaxNameBytes || row.Name == row.Base)
                throw new BytecodeVerificationException("Invalid class lineage row");
            string current = row.Base;
            for (int steps = 0; current.Length != 0; steps++)
            {
                if (steps > Rows.Count || current == row.Name)
                    throw new BytecodeVerificationException($"Class '{row.Name}' lineage is cyclic");
                current = _bases.GetValueOrDefault(current, "");
            }
        }
    }

    private string Next(string name) =>
        _bases.TryGetValue(name, out var parent) ? parent
        : ErrorMembers.IsBuiltinName(name) && name != "Error" ? "Error"
        : name.StartsWith(ErrorMembers.LaneKeyPrefix, StringComparison.Ordinal) ? "Error" : "";

    internal bool IsAssignable(string typeName, string target)
    {
        string current = typeName;
        for (int steps = 0; current.Length != 0 && steps <= Rows.Count + 8; steps++)
        {
            if (current == target) return true;
            current = Next(current);
        }
        return false;
    }

    // Image-less variant for a module without a table: builtin Error family and GC-15 keys only.
    internal static bool IsAssignableWithoutTable(string typeName, string target)
    {
        if (typeName == target) return true;
        if (target != "Error") return false;
        return ErrorMembers.IsBuiltinName(typeName) ||
            typeName.StartsWith(ErrorMembers.LaneKeyPrefix, StringComparison.Ordinal);
    }

    // Nearest builtin Error ancestor of a script class, or null when it is outside the Error family.
    internal string? ErrorBaseOf(string typeName) => _errorBases.GetOrAdd(typeName, name =>
    {
        string current = name;
        for (int steps = 0; current.Length != 0 && steps <= Rows.Count + 8; steps++)
        {
            if (ErrorMembers.IsBuiltinName(current)) return current;
            if (current.StartsWith(ErrorMembers.LaneKeyPrefix, StringComparison.Ordinal)) return "Error";
            current = _bases.GetValueOrDefault(current, "");
        }
        return null;
    });
}
