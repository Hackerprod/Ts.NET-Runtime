using System.Buffers.Binary;

namespace TypeSharp.VM.Bytecode;

internal readonly record struct TaggedGroup(int Start, int Count, string LinkPrefix);
internal readonly record struct TaggedLocation(int Function, int Offset);
internal readonly record struct TaggedMember(string Key, int Function, bool Getter);
internal sealed record TaggedSelection(TaggedLocation Site, TaggedLocation Allocation, IReadOnlyList<TaggedMember> Members);
internal readonly record struct TaggedLoad(TaggedLocation Site, int Target);

// The private table holds image-local function identities, not receivers.
// Objects and callable values carry just a non-rooting seal and the live
// execution-context token. Neither token points back to the image.
internal sealed class TaggedReferenceProofs
{
    internal const int MaxRows = 65536;
    internal const int MaxKeyBytes = 4096;
    internal static bool IsManagedAllocationOperand(string owner) => owner.Length is > 0 and <= MaxKeyBytes &&
        !owner.Contains(':') && !owner.Contains('.') &&
        owner is not ("Object" or "Unknown" or "$Box" or "Uint8Array" or "Date" or "Map" or "Set" or
            "Error" or "RangeError" or "TypeError" or "URIError" or BytecodeModule.StringObjectLiteralOperand);
    internal sealed record Allocation(object Seal, string Owner, BytecodeFunction Producer);
    internal sealed record Lookup(Allocation Origin, IReadOnlyDictionary<string, (bool Getter, BytecodeFunction Body)> Members);
    internal IReadOnlyList<TaggedGroup> Groups { get; }
    internal IReadOnlyList<TaggedSelection> Selections { get; }
    internal IReadOnlyList<TaggedLoad> Loads { get; }
    private readonly Dictionary<(BytecodeFunction, int), Allocation> _allocations = new();
    private readonly Dictionary<(BytecodeFunction, int), Lookup> _lookups = new();
    private readonly Dictionary<(BytecodeFunction, int), BytecodeFunction> _loads = new();
    private readonly Dictionary<object, BytecodeFunction> _targets = new();
    private readonly HashSet<BytecodeFunction> _targetsByIdentity = new(ReferenceEqualityComparer.Instance);

    internal TaggedReferenceProofs(IReadOnlyList<TaggedGroup> groups, IReadOnlyList<TaggedSelection> selections, IReadOnlyList<TaggedLoad> loads)
    {
        Groups = Array.AsReadOnly(groups.ToArray());
        Selections = Array.AsReadOnly(selections.Select(s => s with { Members = Array.AsReadOnly(s.Members.ToArray()) }).ToArray());
        Loads = Array.AsReadOnly(loads.ToArray());
    }

    internal Allocation? AtAllocation(BytecodeFunction function, int offset) => _allocations.GetValueOrDefault((function, offset));
    internal Lookup? AtLookup(BytecodeFunction function, int offset) => _lookups.GetValueOrDefault((function, offset));
    internal BytecodeFunction? AtLoad(BytecodeFunction function, int offset) => _loads.GetValueOrDefault((function, offset));
    internal BytecodeFunction? LiveTarget(object? token) => token != null ? _targets.GetValueOrDefault(token) : null;

    private readonly object _verifyGate = new();

    internal void Verify(BytecodeModule image)
    {
        lock (_verifyGate) VerifyLocked(image);
    }

    private void VerifyLocked(BytecodeModule image)
    {
        if (Groups.Count is 0 or > MaxRows || Selections.Count > MaxRows || Loads.Count > MaxRows)
            throw Invalid();
        int end = 0;
        var byFunction = new Dictionary<int, TaggedGroup>();
        foreach (var group in Groups)
        {
            if (group.Start < end || group.Count <= 0 || group.Start > image.Functions.Length - group.Count ||
                group.LinkPrefix.Length > MaxKeyBytes ||
                group.LinkPrefix.Length != 0 && (!group.LinkPrefix.StartsWith("$module_", StringComparison.Ordinal) ||
                    !group.LinkPrefix.EndsWith('_')))
                throw Invalid();
            end = group.Start + group.Count;
            for (int i = group.Start; i < end; i++) byFunction.Add(i, group);
        }
        var used = new HashSet<int>();
        foreach (var row in Selections) { used.Add(row.Site.Function); used.Add(row.Allocation.Function); }
        foreach (var row in Loads) used.Add(row.Site.Function);
        var boundaries = new Dictionary<int, HashSet<int>>();
        foreach (int owner in used)
        {
            var code = Function(owner).Instructions;
            var offsets = new HashSet<int>();
            for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at])) offsets.Add(at);
            boundaries.Add(owner, offsets);
        }

        // Reverification must neither replace live seals nor accept altered
        // producer/selector identities. Tables are constructed only once.
        int entries = 0;
        var lookupSites = new HashSet<TaggedLocation>();
        foreach (var row in Selections)
        {
            Check(row.Site, Opcodes.ResolveTemplateReference);
            var group = Group(row.Site.Function);
            if (Group(row.Allocation.Function) != group) throw Invalid();
            var producer = Check(row.Allocation, Opcodes.NewObject);
            string owner = Selector(producer, row.Allocation.Offset);
            if (!IsManagedAllocationOperand(owner) || !lookupSites.Add(row.Site) ||
                row.Members.Count == 0 || row.Members.Count > MaxRows - entries)
                throw Invalid();
            entries += row.Members.Count;
            if (!_allocations.TryGetValue((producer, row.Allocation.Offset), out var allocation))
                _allocations.Add((producer, row.Allocation.Offset), allocation = new(new(), owner, producer));
            if (allocation.Owner != owner) throw Invalid();
            var members = new Dictionary<string, (bool Getter, BytecodeFunction Body)>(StringComparer.Ordinal);
            foreach (var member in row.Members)
            {
                var body = Function(member.Function);
                string suffix = $"{owner}::{(member.Getter ? "get:" : "")}{member.Key}";
                if (Group(member.Function) != group || member.Key.Length == 0 ||
                    (body.Name != suffix && (group.LinkPrefix.Length == 0 || body.Name != group.LinkPrefix + suffix)) ||
                    body.ParameterCount < 1 || body.RestParameterIndex == 0 ||
                    member.Getter && (body.ParameterCount != 1 || body.IsAsync || body.IsGenerator) ||
                    body.Name.EndsWith("::.ctor", StringComparison.Ordinal) || !members.TryAdd(member.Key, (member.Getter, body)))
                    throw Invalid();
                if (!member.Getter) Register(body);
            }
            var siteKey = (Function(row.Site.Function), row.Site.Offset);
            if (_lookups.TryGetValue(siteKey, out var existing))
            {
                if (existing.Origin != allocation || existing.Members.Count != members.Count ||
                    members.Any(p => !existing.Members.TryGetValue(p.Key, out var admitted) || admitted != p.Value))
                    throw Invalid();
            }
            else _lookups.Add(siteKey, new(allocation, members));
        }

        var loadSites = new HashSet<TaggedLocation>();
        foreach (var load in Loads)
        {
            var from = Check(load.Site, Opcodes.LoadFunc);
            var target = Function(load.Target);
            var group = Group(load.Site.Function);
            if (group != Group(load.Target)) throw Invalid();
            var name = Selector(from, load.Site.Offset);
            int separator = name.IndexOf("::", StringComparison.Ordinal);
            // A reserved native selector remains unrenamed for ordinary
            // LoadFunc. Only its verified target may use the exact link clone.
            if (!loadSites.Add(load.Site) ||
                (name != target.Name && (group.LinkPrefix.Length == 0 || group.LinkPrefix + name != target.Name)) ||
                separator < 1 || name.EndsWith("::.ctor", StringComparison.Ordinal) || target.ParameterCount == 0 ||
                target.RestParameterIndex == 0 || name.Contains("::get:", StringComparison.Ordinal) ||
                name.Contains("::set:", StringComparison.Ordinal) || name.Contains("::static:", StringComparison.Ordinal) ||
                name.Contains("::sget:", StringComparison.Ordinal) || name.Contains("::sset:", StringComparison.Ordinal))
                throw Invalid();
            var siteKey = (from, load.Site.Offset);
            if (_loads.TryGetValue(siteKey, out var existing))
            {
                if (!ReferenceEquals(existing, target)) throw Invalid();
            }
            else _loads.Add(siteKey, target);
            Register(target);
        }

        TaggedGroup Group(int ordinal) => byFunction.TryGetValue(ordinal, out var group) ? group : throw Invalid();
        BytecodeFunction Function(int ordinal) => (uint)ordinal < (uint)image.Functions.Length ?
            image.Functions[ordinal] : throw Invalid();
        BytecodeFunction Check(TaggedLocation location, byte opcode)
        {
            var function = Function(location.Function);
            if (!boundaries[location.Function].Contains(location.Offset) || function.Instructions[location.Offset] != opcode)
                throw Invalid();
            return function;
        }
        void Register(BytecodeFunction body)
        {
            if (_targetsByIdentity.Add(body)) _targets.Add(body.TaggedCallableIdentity, body);
        }
    }

    private static string Selector(BytecodeFunction from, int offset) =>
        from.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(from.Instructions.AsSpan(offset + 1, 4))];
    private static BytecodeVerificationException Invalid() => new("Invalid tagged member origin or target");
}
