using System.Collections.Concurrent;
using TypeSharp.IR;
using TypeSharp.VM.Interpreter;

namespace TypeSharp.VM.Bytecode;

// What a class name answers by name: the instance methods of the class and of its known ancestors,
// the nearest one per name (function ordinals), and whether that is the whole chain.
internal readonly record struct ClassMemberSet(IReadOnlyDictionary<string, int> Methods, bool Complete);

// RT-97: the instance methods of the classes of one image, derived from the class table functions,
// the marked "Class::name" functions and the class lineage table.
internal sealed class ClassMethods
{
    private static readonly IReadOnlyDictionary<string, int> None = new Dictionary<string, int>();

    private readonly BytecodeModule _module;
    private readonly Dictionary<string, char> _classes;
    private readonly Dictionary<string, Dictionary<string, int>> _own = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ClassMemberSet> _merged = new(StringComparer.Ordinal);

    // Class name -> kind (MethodOperand), from the class tables of the image.
    internal IReadOnlyDictionary<string, char> Classes => _classes;

    internal ClassMethods(BytecodeModule module)
    {
        _module = module;
        _classes = Declarations(module);
        if (_classes.Count == 0)
            return;
        for (int i = 0; i < module.Functions.Length; i++)
        {
            var function = module.Functions[i];
            if (!function.IsMarkedInstanceMethod)
                continue;
            int at = function.Name.IndexOf("::", StringComparison.Ordinal);
            if (at <= 0 || at + 2 >= function.Name.Length)
                continue;
            var owner = function.Name[..at];
            if (!_classes.TryGetValue(owner, out var kind) || kind == MethodOperand.SharedClass)
                continue;
            if (!_own.TryGetValue(owner, out var map))
                _own.Add(owner, map = new(StringComparer.Ordinal));
            map[function.Name[(at + 2)..]] = i;
        }
    }

    // The linker prefixes the name when several modules of the image have a table.
    internal static bool IsClassTable(BytecodeFunction function) =>
        function.Name.EndsWith(MethodOperand.ClassTable, StringComparison.Ordinal) && function.ParameterCount == 0 &&
        function.StringConstants.Length > 0 && function.StringConstants[0] == MethodOperand.ClassTable;

    // Class name -> kind. A name two tables list belongs to two classes (images compiled separately).
    internal static Dictionary<string, char> Declarations(BytecodeModule module)
    {
        var classes = new Dictionary<string, char>(StringComparer.Ordinal);
        foreach (var function in module.Functions)
        {
            if (!IsClassTable(function))
                continue;
            for (int i = 1; i < function.StringConstants.Length; i++)
            {
                var entry = function.StringConstants[i];
                if (entry.Length < 2)
                    continue;
                if (!classes.TryAdd(entry[1..], entry[0]))
                    classes[entry[1..]] = MethodOperand.SharedClass;
            }
        }
        return classes;
    }

    internal ClassMemberSet For(string typeName) => _classes.Count == 0
        ? new(None, false) : _merged.GetOrAdd(typeName, Merge);

    // The walk stops, incomplete, at the first class whose name or base the image cannot vouch for:
    // one compiled before the tables existed, a shared name, or a base no lineage row names.
    private ClassMemberSet Merge(string typeName)
    {
        var methods = new Dictionary<string, int>(StringComparer.Ordinal);
        var current = typeName;
        for (int steps = 0; steps <= _classes.Count; steps++)
        {
            if (!_classes.TryGetValue(current, out var kind))
                return new(methods, current != typeName && ErrorMembers.IsBuiltinName(current));
            if (kind == MethodOperand.SharedClass)
                break;
            if (_own.TryGetValue(current, out var own))
                foreach (var entry in own)
                    methods.TryAdd(entry.Key, entry.Value);
            if (kind == MethodOperand.RootClass)
                return new(methods, true);
            if (kind == MethodOperand.DerivedClass)
                current = _module.ClassLineage?.BaseOf(current) ?? "";
            else if (MethodOperand.ErrorNamedBaseOf(kind) is { } named && _classes.ContainsKey(named))
                current = named; // a class of the image, never the builtin of that name
            else
                break;
        }
        return new(methods, false);
    }
}
