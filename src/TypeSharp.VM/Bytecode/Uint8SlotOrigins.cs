using System.Buffers.Binary;

namespace TypeSharp.VM.Bytecode;

internal readonly record struct Uint8SlotDeclaration(int Group, string Owner, int Base, byte Fields, byte Barriers,
    int ValueOf, int Text, byte Mangled);
internal readonly record struct Uint8SlotSite(int Function, int Offset, int Declaration);
internal sealed record Uint8SlotOrigin(object Owner, object Registration, int OriginalFunction, int Offset);
internal sealed record Uint8SlotTables(IReadOnlyList<Uint8LengthGroup> Groups,
    IReadOnlyList<Uint8SlotDeclaration> Declarations, IReadOnlyList<Uint8SlotSite> Sites);

/// <summary>A verified image's independent ordinal-based byte operand eligibility.</summary>
internal sealed class Uint8SlotOrigins
{
    private const int MaxRows = Uint8LengthOrigins.MaxRows;
    private readonly BytecodeModule _image;
    internal Uint8SlotTables Tables { get; }
    private Lookups? _lookups;

    private sealed record Lookups(Dictionary<(BytecodeFunction, int), Uint8SlotOrigin> Allocation,
        Dictionary<Uint8SlotOrigin, Targets> Reverse);
    private readonly record struct Target(int Ordinal, BytecodeFunction? Function);
    private readonly record struct Targets(Target ValueOf, Target Text);

    internal Uint8SlotOrigins(BytecodeModule image, Uint8SlotTables tables)
    {
        _image = image;
        Tables = new(Array.AsReadOnly(tables.Groups.ToArray()), Array.AsReadOnly(tables.Declarations.ToArray()),
            Array.AsReadOnly(tables.Sites.ToArray()));
    }

    internal Uint8SlotOrigin? GetOrigin(BytecodeFunction function, int offset) =>
        Volatile.Read(ref _lookups)?.Allocation.GetValueOrDefault((function, offset));

    internal bool TryGetTargets(Uint8SlotOrigin? origin, out BytecodeFunction? value, out BytecodeFunction? text)
    {
        value = text = null;
        if (origin == null || Volatile.Read(ref _lookups) is not { } lookups ||
            !lookups.Reverse.TryGetValue(origin, out var targets))
            return false;
        if (targets.ValueOf.Function != null && !ReferenceEquals(_image.Functions[targets.ValueOf.Ordinal], targets.ValueOf.Function) ||
            targets.Text.Function != null && !ReferenceEquals(_image.Functions[targets.Text.Ordinal], targets.Text.Function))
            return false;
        value = targets.ValueOf.Function;
        text = targets.Text.Function;
        return true;
    }

    internal void AttachLinked(object generation, IReadOnlyList<object> registrations)
    {
        Require(registrations.Count == Tables.Groups.Count &&
            registrations.Distinct(ReferenceEqualityComparer.Instance).Count() == registrations.Count,
            "registration identities");
        Volatile.Write(ref _lookups, VerifyTables(generation, registrations));
    }

    internal void Verify()
    {
        if (Volatile.Read(ref _lookups) != null)
        {
            // Validate again when called for externally accessible image arrays.
            VerifyTables(null, null);
            return;
        }
        var standalone = VerifyTables(new object(), Tables.Groups.Select(_ => new object()).ToArray())!;
        Interlocked.CompareExchange(ref _lookups, standalone, null);
    }

    private static void Require(bool condition, string detail)
    {
        if (!condition) throw new BytecodeVerificationException("Invalid Uint8Array slot proof: " + detail);
    }

    private Lookups? VerifyTables(object? generation, IReadOnlyList<object>? registrations)
    {
        var (groups, declarations, sites) = Tables;
        Require(groups.Count is > 0 and <= MaxRows && declarations.Count is > 0 and <= MaxRows &&
            sites.Count is > 0 and <= MaxRows, "table counts");
        int end = 0;
        long textBytes = 0;
        void AccountText(string text)
        {
            Require(text.Length <= Uint8LengthOrigins.MaxTextBytes, "text length");
            textBytes += BytecodeVerifier.MathHookUtf8.GetByteCount(text);
            Require(textBytes <= Uint8LengthOrigins.MaxTextBytes, "total text");
        }
        foreach (var g in groups)
        {
            Require(g.FunctionStart >= end && g.FunctionCount > 0 &&
                (long)g.FunctionStart + g.FunctionCount <= _image.Functions.Length, "group interval");
            end = g.FunctionStart + g.FunctionCount;
            AccountText(g.LinkPrefix);
            Require(g.LinkPrefix.All(ch => char.IsLetterOrDigit(ch) || ch == '_'), "link prefix");
        }

        bool Contains(int group, int ordinal)
        {
            var g = groups[group];
            return ordinal >= g.FunctionStart && ordinal - g.FunctionStart < g.FunctionCount;
        }

        var owners = new HashSet<(int, string)>();
        var claimed = new HashSet<int>();
        var nearest = new Targets[declarations.Count];
        var candidate = new bool[declarations.Count];
        Target Own(Uint8SlotDeclaration d, int ordinal, string selector, byte bit, Target inherited)
        {
            bool mangled = (d.Mangled & bit) != 0;
            if ((d.Barriers & bit) != 0)
            {
                Require(ordinal == -1 && !mangled, "barrier slot");
                return new(-2, null);
            }
            if (ordinal == -1)
            {
                Require(!mangled, "absent slot");
                return inherited;
            }
            Require(Contains(d.Group, ordinal) && claimed.Add(ordinal), "target ordinal");
            var fn = _image.Functions[ordinal];
            string prefix = groups[d.Group].LinkPrefix;
            var name = fn.Name.AsSpan();
            if (mangled)
            {
                const string marker = "$module_";
                int endPrefix = marker.Length + prefix.Length;
                Require(prefix.Length != 0 && name.Length > endPrefix && name.StartsWith(marker, StringComparison.Ordinal) &&
                    name.Slice(marker.Length, prefix.Length).SequenceEqual(prefix) && name[endPrefix] == '_', "mangled target");
                name = name[(endPrefix + 1)..];
            }
            Require(name.Length == d.Owner.Length + 2 + selector.Length &&
                name.StartsWith(d.Owner, StringComparison.Ordinal) && name.Slice(d.Owner.Length, 2).SequenceEqual("::") &&
                name[(d.Owner.Length + 2)..].SequenceEqual(selector) &&
                fn.ParameterCount == 1 && fn.RestParameterIndex == -1 &&
                !fn.IsAsync && !fn.IsGenerator && fn.Instructions.Length != 0, "target shape");
            return new(ordinal, fn);
        }
        for (int i = 0; i < declarations.Count; i++)
        {
            var d = declarations[i];
            AccountText(d.Owner);
            Require((uint)d.Group < (uint)groups.Count && BytecodeVerifier.IsMathHookOwner(d.Owner) &&
                owners.Add((d.Group, d.Owner)) && d.Fields <= 3 && d.Mangled <= 3 && d.Barriers <= 3, "declaration");
            Require(d.Base == -1 || d.Base >= 0 && d.Base < i && declarations[d.Base].Group == d.Group,
                "declaration ancestry");
            var parent = d.Base < 0 ? new Targets(new(-1, null), new(-1, null)) : nearest[d.Base];
            nearest[i] = new(Own(d, d.ValueOf, "valueOf", 1, parent.ValueOf),
                Own(d, d.Text, "toString", 2, parent.Text));
            candidate[i] = d.Fields != 0 || d.ValueOf >= 0 || d.Text >= 0 || d.Base >= 0 && candidate[d.Base];
        }

        var allocation = generation != null ? new Dictionary<(BytecodeFunction, int), Uint8SlotOrigin>(sites.Count) : null;
        var reverse = generation != null ? new Dictionary<Uint8SlotOrigin, Targets>(sites.Count) : null;
        var used = new bool[declarations.Count];
        var usedGroup = new bool[groups.Count];
        int priorFunction = -1, priorOffset = -1, cursor = 0;
        foreach (var site in sites)
        {
            Require((uint)site.Declaration < (uint)declarations.Count && site.Offset >= 0 &&
                (site.Function > priorFunction || site.Function == priorFunction && site.Offset > priorOffset), "site order");
            var d = declarations[site.Declaration];
            Require(candidate[site.Declaration] && Contains(d.Group, site.Function) &&
                nearest[site.Declaration].ValueOf.Ordinal >= -1 && nearest[site.Declaration].Text.Ordinal >= -1,
                "site ancestry");
            used[site.Declaration] = true;
            usedGroup[d.Group] = true;
            var fn = _image.Functions[site.Function];
            if (site.Function != priorFunction) cursor = 0;
            var code = fn.Instructions;
            while (cursor < site.Offset && cursor < code.Length)
                cursor += OpcodeFormats.InstructionSize(code[cursor]);
            Require(cursor == site.Offset && cursor < code.Length && code[cursor] == Opcodes.NewObject &&
                fn.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(cursor + 1, 4))] == d.Owner,
                "site allocation");
            if (generation != null)
            {
                var origin = new Uint8SlotOrigin(generation, registrations![d.Group],
                    site.Function - groups[d.Group].FunctionStart, site.Offset);
                Require(allocation!.TryAdd((fn, site.Offset), origin) &&
                    reverse!.TryAdd(origin, nearest[site.Declaration]), "ambiguous allocation identity");
            }
            priorFunction = site.Function;
            priorOffset = site.Offset;
        }
        for (int i = declarations.Count - 1; i >= 0; i--)
        {
            Require(used[i], "unused declaration");
            if (declarations[i].Base >= 0) used[declarations[i].Base] = true;
        }
        Require(usedGroup.All(x => x), "unused source group");
        return generation != null ? new Lookups(allocation!, reverse!) : null;
    }
}
