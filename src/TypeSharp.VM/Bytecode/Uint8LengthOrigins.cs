using System.Buffers.Binary;

namespace TypeSharp.VM.Bytecode;

internal enum Uint8LengthDescriptor { Absent, Barrier, Getter }

internal readonly record struct Uint8LengthGroup(int FunctionStart, int FunctionCount, string LinkPrefix);
internal readonly record struct Uint8LengthDeclaration(int Group, string Owner, int Base,
    Uint8LengthDescriptor Descriptor, int Getter, bool Mangled);
internal readonly record struct Uint8LengthSite(int Function, int Offset, int Declaration, int Getter);
internal sealed record Uint8LengthOrigin(object Owner, object Registration, int OriginalFunction, int Offset);

/// <summary>One verified image's internal allocation and reverse lookups.</summary>
internal sealed class Uint8LengthOrigins
{
    internal const int MaxRows = 1_000_000;
    internal const int MaxTextBytes = 1_000_000;
    internal const int NoBase = -1;
    internal const int OpaqueBase = -2;
    private readonly BytecodeModule _image;
    internal IReadOnlyList<Uint8LengthGroup> Groups { get; }
    internal IReadOnlyList<Uint8LengthDeclaration> Declarations { get; }
    internal IReadOnlyList<Uint8LengthSite> Sites { get; }

    private Lookups? _lookups;
    private sealed record Lookups(Dictionary<(BytecodeFunction, int), Uint8LengthOrigin> Allocation,
        Dictionary<Uint8LengthOrigin, (int Ordinal, BytecodeFunction Getter)> Reverse);

    internal Uint8LengthOrigins(BytecodeModule image, IReadOnlyList<Uint8LengthGroup> groups,
        IReadOnlyList<Uint8LengthDeclaration> declarations, IReadOnlyList<Uint8LengthSite> sites)
    {
        _image = image;
        Groups = Array.AsReadOnly(groups.ToArray());
        Declarations = Array.AsReadOnly(declarations.ToArray());
        Sites = Array.AsReadOnly(sites.ToArray());
    }

    private Lookups CreateLookups(object owner, IReadOnlyList<object> registrations)
    {
        var allocation = new Dictionary<(BytecodeFunction, int), Uint8LengthOrigin>(Sites.Count);
        var reverse = new Dictionary<Uint8LengthOrigin, (int Ordinal, BytecodeFunction Getter)>(Sites.Count);
        foreach (var site in Sites)
        {
            int group = Declarations[site.Declaration].Group;
            var origin = new Uint8LengthOrigin(owner, registrations[group],
                site.Function - Groups[group].FunctionStart, site.Offset);
            allocation.Add((_image.Functions[site.Function], site.Offset), origin);
            reverse.Add(origin, (site.Getter, _image.Functions[site.Getter]));
        }
        return new Lookups(allocation, reverse);
    }

    internal void AttachLinked(object generation, IReadOnlyList<object> registrations)
    {
        if (registrations.Count != Groups.Count || registrations.Distinct(ReferenceEqualityComparer.Instance).Count() != Groups.Count)
            throw new BytecodeVerificationException("Invalid Uint8Array source registration identities");
        Volatile.Write(ref _lookups, CreateLookups(generation, registrations));
    }

    internal Uint8LengthOrigin? GetOrigin(BytecodeFunction function, int offset) =>
        Volatile.Read(ref _lookups)?.Allocation.GetValueOrDefault((function, offset));

    internal BytecodeFunction? GetGetter(Uint8LengthOrigin? origin)
    {
        if (origin != null && Volatile.Read(ref _lookups) is { } lookups &&
            lookups.Reverse.TryGetValue(origin, out var match) &&
            ReferenceEquals(_image.Functions[match.Ordinal], match.Getter))
            return match.Getter;
        return null;
    }

    internal void Verify()
    {
        static void Require(bool condition, string detail)
        {
            if (!condition) throw new BytecodeVerificationException("Invalid Uint8Array length proof: " + detail);
        }

        Require(Groups.Count is > 0 and <= MaxRows && Declarations.Count is > 0 and <= MaxRows &&
                Sites.Count is > 0 and <= MaxRows, "table counts");
        int end = 0;
        foreach (var g in Groups)
        {
            Require(g.FunctionStart >= end && g.FunctionCount > 0 &&
                (long)g.FunctionStart + g.FunctionCount <= _image.Functions.Length,
                "source group bounds/order");
            end = g.FunctionStart + g.FunctionCount;
            Require(g.LinkPrefix.Length <= MaxTextBytes &&
                g.LinkPrefix.All(ch => char.IsLetterOrDigit(ch) || ch == '_') &&
                BytecodeVerifier.MathHookUtf8.GetByteCount(g.LinkPrefix) <= MaxTextBytes, "link prefix");
        }

        bool Contains(int group, int function)
        {
            var g = Groups[group];
            return function >= g.FunctionStart && function - g.FunctionStart < g.FunctionCount;
        }

        var nearest = new int[Declarations.Count];
        var owners = new HashSet<(int Group, string Owner)>();
        var claimed = new HashSet<int>();
        for (int i = 0; i < Declarations.Count; ++i)
        {
            var d = Declarations[i];
            Require((uint)d.Group < (uint)Groups.Count && BytecodeVerifier.IsMathHookOwner(d.Owner) &&
                owners.Add((d.Group, d.Owner)), "declaration origin");
            Require(d.Base is NoBase or OpaqueBase ||
                d.Base >= 0 && d.Base < i && Declarations[d.Base].Group == d.Group, "base declaration");
            switch (d.Descriptor)
            {
                case Uint8LengthDescriptor.Absent:
                    Require(d.Getter == -1 && !d.Mangled, "absent descriptor");
                    nearest[i] = d.Base >= 0 ? nearest[d.Base] : -1;
                    break;
                case Uint8LengthDescriptor.Barrier:
                    Require(d.Getter == -1 && !d.Mangled, "descriptor barrier");
                    nearest[i] = -1;
                    break;
                case Uint8LengthDescriptor.Getter:
                    Require(Contains(d.Group, d.Getter) && claimed.Add(d.Getter), "getter source function");
                    var fn = _image.Functions[d.Getter];
                    string prefix = Groups[d.Group].LinkPrefix;
                    string expected = (d.Mangled ? "$module_" + prefix + "_" : "") + d.Owner + "::get:length";
                    Require((!d.Mangled || prefix.Length > 0) && fn.Name == expected &&
                        fn.ParameterCount == 1 && fn.RestParameterIndex == -1 &&
                        !fn.IsAsync && !fn.IsGenerator && fn.Instructions.Length != 0, "getter shape");
                    nearest[i] = d.Getter;
                    break;
                default:
                    throw new BytecodeVerificationException("Invalid Uint8Array length descriptor");
            }
        }

        int priorFunction = -1, priorOffset = -1, cursor = 0;
        var used = new bool[Declarations.Count];
        var usedGroup = new bool[Groups.Count];
        foreach (var site in Sites)
        {
            Require((uint)site.Declaration < (uint)Declarations.Count && site.Offset >= 0 &&
                (site.Function > priorFunction || site.Function == priorFunction && site.Offset > priorOffset),
                "site declaration/order");
            var d = Declarations[site.Declaration];
            Require(Contains(d.Group, site.Function) && site.Getter >= 0 &&
                nearest[site.Declaration] == site.Getter, "site ancestry");
            used[site.Declaration] = true;
            usedGroup[d.Group] = true;
            if (site.Function != priorFunction) cursor = 0;
            var fn = _image.Functions[site.Function];
            var code = fn.Instructions;
            while (cursor < site.Offset && cursor < code.Length)
                cursor += OpcodeFormats.InstructionSize(code[cursor]);
            Require(cursor == site.Offset && cursor < code.Length && code[cursor] == Opcodes.NewObject &&
                fn.StringConstants[BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(cursor + 1, 4))] == d.Owner,
                "site allocation instruction");
            priorFunction = site.Function;
            priorOffset = site.Offset;
        }
        for (int i = Declarations.Count - 1; i >= 0; --i)
        {
            Require(used[i], "unused declaration");
            if (Declarations[i].Base >= 0) used[Declarations[i].Base] = true;
        }
        Require(usedGroup.All(x => x), "unused source group");

        if (Volatile.Read(ref _lookups) == null)
        {
            var registrations = Groups.Select(_ => new object()).ToArray();
            var standalone = CreateLookups(new object(), registrations);
            Interlocked.CompareExchange(ref _lookups, standalone, null);
        }
    }
}
