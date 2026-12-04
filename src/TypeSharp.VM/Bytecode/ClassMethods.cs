using System.Collections.Concurrent;
using TypeSharp.IR;
using TypeSharp.VM.Interpreter;

namespace TypeSharp.VM.Bytecode;

// A method some subclass overrides: the declaring class, the name, and the function each receiver
// class selects, filled as receivers are seen.
internal sealed record VirtualMethod(string Owner, string Name)
{
    // A field of a subclass redeclares the method: an own member of the object wins over it.
    internal bool RedeclaredAsField { get; set; }

    internal ConcurrentDictionary<string, int> Targets { get; } = new(StringComparer.Ordinal);
}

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
    // The script bases of classes of unknown base kind, and whether the fields of each class count.
    private readonly Dictionary<string, string> _fieldBases = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _vouched = new(StringComparer.Ordinal);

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
        Overridden = FindOverridden();
    }

    // RT-97: indexed by function ordinal, or null when no method of the image is declared again below
    // its class. A typed call that names such a function runs the receiver's method or field. Built
    // from the whole image, so every link sees the overrides of the images it holds.
    internal VirtualMethod?[]? Overridden { get; }

    private VirtualMethod?[]? FindOverridden()
    {
        VirtualMethod?[]? table = null;
        foreach (var (type, own) in _own)
        {
            var current = ParentOf(type);
            for (int steps = 0; current != null && steps < _classes.Count; steps++, current = ParentOf(current))
            {
                if (!_own.TryGetValue(current, out var inherited))
                    continue;
                foreach (var name in own.Keys)
                    if (inherited.TryGetValue(name, out int ordinal))
                    {
                        table ??= new VirtualMethod?[_module.Functions.Length];
                        table[ordinal] ??= new(current, name);
                    }
            }
        }
        foreach (var entry in FieldEntries(_module))
        {
            if (entry[0] == MethodOperand.FieldBase)
            {
                int split = entry.IndexOf(MethodOperand.FieldBaseSeparator);
                if (split > 1)
                    _fieldBases.TryAdd(entry[1..split], entry[(split + 1)..]);
                continue;
            }
            var name = entry[1..];
            int at = name.IndexOf("::", StringComparison.Ordinal);
            if (at <= 0 || !_module.FunctionIndex.TryGetValue(name, out int ordinal) ||
                _module.Functions[ordinal].IsMarkedStaticMethod)
                continue;
            table ??= new VirtualMethod?[_module.Functions.Length];
            (table[ordinal] ??= new(name[..at], name[(at + 2)..])).RedeclaredAsField = true;
        }
        return table;
    }

    // The class table entries that concern fields redeclaring methods, which declare no class.
    internal static HashSet<string> FieldEntries(BytecodeModule module)
    {
        var entries = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in module.Functions)
            if (IsClassTable(function))
                foreach (var entry in function.StringConstants.AsSpan(1))
                    if (IsFieldEntry(entry))
                        entries.Add(entry);
        return entries;
    }

    private static bool IsFieldEntry(string entry) =>
        entry.Length > 1 && entry[0] is MethodOperand.FieldOverMethod or MethodOperand.FieldBase;

    // True when an own field of an instance of `type` may replace a method in a typed call: no class
    // of its chain shares its name, since classes sharing a name also share a constructor and the
    // field could be another class's.
    internal bool VouchesForFields(string type) => _vouched.GetOrAdd(type, Vouch);

    private bool Vouch(string type)
    {
        string? current = type;
        for (int steps = 0; current != null && steps <= _classes.Count; steps++)
        {
            if (!_classes.TryGetValue(current, out var kind))
                return current != type && ErrorMembers.IsBuiltinName(current);
            if (kind == MethodOperand.SharedClass)
                return false;
            if (kind == MethodOperand.RootClass)
                return true;
            current = ParentOf(current) ?? _fieldBases.GetValueOrDefault(current);
        }
        return false;
    }

    // The base of a class when the class tables vouch for it, else null.
    private string? ParentOf(string type)
    {
        if (!_classes.TryGetValue(type, out var kind))
            return null;
        if (kind == MethodOperand.DerivedClass)
            return _module.ClassLineage?.BaseOf(type) is { Length: > 0 } parent ? parent : null;
        return MethodOperand.ErrorNamedBaseOf(kind) is { } named && _classes.ContainsKey(named) ? named : null;
    }

    // The function a typed call of `declared` (ordinal) runs on an instance of `type`: that of the
    // nearest class from `type` up to the declaring one, when the tables show that `type` descends
    // from it; else the declared one.
    internal int Select(VirtualMethod declared, int ordinal, string type) =>
        type == declared.Owner ? ordinal
        : declared.Targets.TryGetValue(type, out int target) ? target
        : declared.Targets.GetOrAdd(type, Find(declared, ordinal, type));

    private int Find(VirtualMethod declared, int ordinal, string type)
    {
        if (type == "Object") // literals and host objects, whatever a class of that name extends
            return ordinal;
        int found = -1;
        string? current = type;
        for (int steps = 0; current != null && steps <= _classes.Count; steps++, current = ParentOf(current))
        {
            if (current == declared.Owner)
                return found < 0 ? ordinal : found;
            if (!_classes.TryGetValue(current, out var kind) || kind == MethodOperand.SharedClass)
                break;
            if (found < 0 && _own.TryGetValue(current, out var own) && own.TryGetValue(declared.Name, out int nearest))
                found = nearest;
        }
        return ordinal;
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
                if (entry.Length < 2 || IsFieldEntry(entry))
                    continue;
                if (!classes.TryAdd(entry[1..], entry[0]))
                    classes[entry[1..]] = MethodOperand.SharedClass;
            }
        }
        return classes;
    }

    // Results of ResolveSuper that are not a function ordinal.
    internal const int NoSuperMethod = -1, SuperIsErrorText = -2;

    // The function of a `super.m(...)` operand: a function ordinal, or one of the above. A walk goes
    // up from `type` while the image can vouch for the chain and stops at what it cannot follow.
    internal int ResolveSuper(char find, string type, string member)
    {
        if (find == MethodOperand.SuperErrorText)
            return member == "toString" ? SuperIsErrorText : NoSuperMethod;
        if (find == MethodOperand.SuperExact)
            return Unmarked(type + "::" + member);
        var current = type;
        int limit = _classes.Count + (_module.ClassLineage?.Rows.Count ?? 0);
        for (int steps = 0; current.Length != 0 && steps <= limit; steps++)
        {
            if (_classes.TryGetValue(current, out var kind))
            {
                if (kind == MethodOperand.SharedClass)
                    return NoSuperMethod;
                if (_own.TryGetValue(current, out var own) && own.TryGetValue(member, out int ordinal))
                    return ordinal;
                if (kind == MethodOperand.DerivedClass)
                    current = _module.ClassLineage?.BaseOf(current) ?? "";
                else if (MethodOperand.ErrorNamedBaseOf(kind) is { } named && _classes.ContainsKey(named))
                    current = named;
                else
                    return NoSuperMethod;
                continue;
            }
            // A class of an image without the tables, or a builtin.
            if (Unmarked(current + "::" + member) is var found && found != NoSuperMethod)
                return found;
            var parent = _module.ClassLineage?.BaseOf(current) ?? "";
            if (parent.Length == 0)
                return member == "toString" && ErrorMembers.IsBuiltinName(current) ? SuperIsErrorText : NoSuperMethod;
            current = parent;
        }
        return NoSuperMethod;
    }

    // Results of ResolveConstructor that are not a function ordinal: the chain has no constructor, or
    // the image cannot tell.
    internal const int NoConstructor = -1, UnknownConstructor = -2;

    // RT-97: the constructor a `super()` naming `type` runs when no function "type::.ctor" exists: a
    // class without a constructor passes the call to its base. Only classes the image can vouch for
    // are followed.
    internal int ResolveConstructor(string type)
    {
        var current = type;
        for (int steps = 0; steps <= _classes.Count; steps++)
        {
            if (!_classes.TryGetValue(current, out var kind) || kind == MethodOperand.SharedClass)
                break;
            if (_module.FunctionIndex.TryGetValue(current + ConstructorSuffix, out int ordinal))
                return ordinal;
            if (kind == MethodOperand.RootClass)
                return NoConstructor;
            if (kind == MethodOperand.DerivedClass)
                current = _module.ClassLineage?.BaseOf(current) ?? "";
            else if (MethodOperand.ErrorNamedBaseOf(kind) is { } named)
                current = named;
            else
                break;
        }
        return UnknownConstructor;
    }

    internal const string ConstructorSuffix = "::.ctor";

    // The function of that name unless it is a static method.
    private int Unmarked(string name) =>
        _module.FunctionIndex.TryGetValue(name, out int ordinal) && !_module.Functions[ordinal].IsMarkedStaticMethod
            ? ordinal : NoSuperMethod;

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
