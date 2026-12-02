using System.Text;
using TypeSharp.VM.Bytecode;

namespace TypeSharp.Hosting;

// RT-30 (mitigation): runtime class identity is the plain class name, so two
// modules that declare the same class name with runtime members (fields,
// methods, accessors, constructor, static members) silently share one
// `Name::member` namespace and the instances dispatch to the wrong module or
// to nothing. Until a per-module class identity exists (RT-30b), such programs
// are rejected with a diagnostic instead of returning wrong values.
//
// Exempt: the classes whose identity the existing link schemes already carry,
// i.e. ordinary Error subclasses (reserved GC-15 key as the class prefix, so
// they never share a plain name) and classes that participate in the
// Uint8Array length/slot, Math hook, tagged reference, typed dot and declared
// class proof tables, which key their rows on exact functions of their own image.
internal static class DuplicateClassValidator
{
    internal sealed record ModuleImage(string Name, string FilePath, BytecodeModule Bytecode);

    private sealed class ClassUse
    {
        public bool HasMembers;
        public bool Exempt;
        // Listed in the module's class lineage table (a declaration, even without members).
        public bool Declared;
    }

    internal static void Validate(IEnumerable<ModuleImage> modules)
    {
        var byClass = new Dictionary<string, List<(ModuleImage Module, ClassUse Use)>>(StringComparer.Ordinal);
        // RT-12c: runtime `instanceof` compares class names, so a class used as an instanceof
        // target must be unique even when it has no members (empty same-named classes pass
        // otherwise, see EmptyClassesWithTheSameNameAreNotRejected).
        var instanceofTargets = new HashSet<string>(StringComparer.Ordinal);
        // RT-54: the linker refuses two modules that give one class name different bases; report it here, at
        // build, instead of as a BytecodeVerificationException on the first invocation. Recorded while scanning
        // and thrown after the member-conflict check below, so that check keeps precedence (and its exception type).
        var firstBase = new Dictionary<string, (string Base, ModuleImage Module)>(StringComparer.Ordinal);
        string? lineageConflict = null;
        foreach (var module in modules)
        {
            if (module.Bytecode.ClassLineage is { } rows)
                foreach (var row in rows.Rows)
                {
                    if (!firstBase.TryGetValue(row.Name, out var seen)) firstBase[row.Name] = (row.Base, module);
                    else if (seen.Base != row.Base)
                        lineageConflict ??=
                            $"Class '{row.Name}' is declared in both '{seen.Module.FilePath}' and '{module.FilePath}' with different base classes; " +
                            "same-named classes in different modules are not supported yet. Rename one of them.";
                }
            foreach (var (name, use) in CollectClasses(module.Bytecode))
            {
                if (!byClass.TryGetValue(name, out var list))
                    byClass[name] = list = new();
                list.Add((module, use));
            }
            foreach (var target in InstanceofTargets(module.Bytecode))
                instanceofTargets.Add(target);
        }

        foreach (var name in byClass.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            bool target = instanceofTargets.Contains(name);
            var declaring = byClass[name].Where(entry => entry.Use.HasMembers || target && entry.Use.Declared).ToList();
            if (declaring.Count < 2 || declaring.All(entry => entry.Use.Exempt))
                continue;
            var files = declaring.Select(entry => entry.Module.FilePath).OrderBy(p => p, StringComparer.Ordinal).ToList();
            var message = new StringBuilder();
            message.Append($"Class '{name}' is declared in both '{files[0]}' and '{files[1]}'");
            if (files.Count > 2)
                message.Append($" (and {files.Count - 2} more)");
            message.Append("; same-named classes with members in different modules are not supported yet. Rename one of them.");
            throw new InvalidOperationException(message.ToString());
        }

        if (lineageConflict != null)
            throw new BytecodeVerificationException(lineageConflict);
    }

    private static Dictionary<string, ClassUse> CollectClasses(BytecodeModule image)
    {
        var classes = new Dictionary<string, ClassUse>(StringComparer.Ordinal);
        ClassUse Get(string name)
        {
            if (!classes.TryGetValue(name, out var use))
                classes[name] = use = new ClassUse();
            return use;
        }

        var functionClass = new string?[image.Functions.Length];
        for (int i = 0; i < image.Functions.Length; i++)
        {
            var function = image.Functions[i];
            string? owner = OwnerOfMember(function.Name);
            if (owner != null)
            {
                functionClass[i] = owner;
                Get(owner).HasMembers = true;
            }
            // Static fields live in globals named `$static:Class:field`.
            foreach (var constant in function.StringConstants)
                if (constant.StartsWith("$static:", StringComparison.Ordinal))
                {
                    int end = constant.IndexOf(':', 8);
                    if (end > 8 && !constant.Contains("::", StringComparison.Ordinal))
                        Get(constant[8..end]).HasMembers = true;
                }
        }

        if (image.ClassLineage is { } lineage)
            foreach (var row in lineage.Rows)
                if (OwnerOfMember(row.Name + "::x") != null)
                    Get(row.Name).Declared = true;

        void ExemptOrdinal(int ordinal)
        {
            if (ordinal >= 0 && ordinal < functionClass.Length && functionClass[ordinal] is { } owner)
                Get(owner).Exempt = true;
        }
        void ExemptOwner(string owner)
        {
            if (classes.TryGetValue(owner, out var use)) use.Exempt = true;
        }

        foreach (var site in image.MathHookSites)
        {
            ExemptOwner(site.Owner);
            ExemptOrdinal(site.ValueOfFunction);
            ExemptOrdinal(site.ToStringFunction);
        }
        if (image.Uint8LengthOrigins is { } length)
            foreach (var row in length.Declarations)
            {
                ExemptOwner(row.Owner);
                ExemptOrdinal(row.Getter);
            }
        if (image.Uint8SlotOrigins is { } slots)
            foreach (var row in slots.Tables.Declarations)
            {
                ExemptOwner(row.Owner);
                ExemptOrdinal(row.ValueOf);
                ExemptOrdinal(row.Text);
            }
        if (image.TaggedReferences is { } tagged)
        {
            foreach (var selection in tagged.Selections)
                foreach (var member in selection.Members)
                    ExemptOrdinal(member.Function);
            foreach (var load in tagged.Loads)
                ExemptOrdinal(load.Target);
        }
        if (image.TypedDotTags is { } dot)
        {
            foreach (var site in dot.Sites)
                ExemptOrdinal(site.Target);
            foreach (var load in dot.Loads)
                ExemptOrdinal(load.Target);
        }
        if (image.DeclaredClasses is { } declared)
            foreach (var row in declared)
            {
                ExemptOwner(row.DisplayName);
                ExemptOrdinal(row.CtorOrdinal);
            }
        return classes;
    }

    private static IEnumerable<string> InstanceofTargets(BytecodeModule image)
    {
        foreach (var function in image.Functions)
        {
            var code = function.Instructions;
            for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
                if (code[at] == Opcodes.InstanceOfClass)
                    yield return function.StringConstants[System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(at + 1, 4))];
        }
    }

    // `Class::member` functions of a class. Compiler-internal functions start
    // with `$` and reserved Error keys with a control character: not plain names.
    private static string? OwnerOfMember(string functionName)
    {
        int at = functionName.IndexOf("::", StringComparison.Ordinal);
        if (at <= 0 || at + 2 >= functionName.Length)
            return null;
        char first = functionName[0];
        if (first == '$' || char.IsControl(first))
            return null;
        for (int i = 0; i < at; i++)
            if (!(char.IsLetterOrDigit(functionName[i]) || functionName[i] == '_' || functionName[i] == '$'))
                return null;
        return functionName[..at];
    }
}
