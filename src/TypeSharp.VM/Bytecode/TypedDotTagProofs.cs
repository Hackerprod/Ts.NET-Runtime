using System.Runtime.CompilerServices;
using TypeSharp.VM.Memory;

namespace TypeSharp.VM.Bytecode;

internal readonly record struct TypedDotSite(TaggedLocation Resolve, int InvokeOffset, int Target, string Key, bool Getter);

/// <summary>Exact ordinals in one source module (or their verified linked clones).</summary>
internal sealed class TypedDotTagProofs(IReadOnlyList<TaggedGroup> groups, IReadOnlyList<TypedDotSite> sites,
    IReadOnlyList<TaggedLoad> loads)
{
    internal const int MaxRows = TaggedReferenceProofs.MaxRows;
    internal IReadOnlyList<TaggedGroup> Groups { get; } = Array.AsReadOnly(groups.ToArray());
    internal IReadOnlyList<TypedDotSite> Sites { get; } = Array.AsReadOnly(sites.ToArray());
    internal IReadOnlyList<TaggedLoad> Loads { get; } = Array.AsReadOnly(loads.ToArray());
    // These tokens have no back-reference to the image, bodies, or contexts.
    internal object ImageIdentity { get; } = new();
    private readonly ConditionalWeakTable<BytecodeFunction, ReceiptMap> _receipts = new();
    private Verified? _verified;

    internal sealed class Receipt : TsValue
    {
        public override TsValueType ValueType => TsValueType.Void;
        public override object? RawValue => null;
    }

    internal sealed record Selection(BytecodeFunction Body, string Key, bool Getter, Receipt Receipt);
    private sealed class ReceiptMap { internal Dictionary<int, Receipt> Rows { get; } = new(); }
    private sealed record Verified(Dictionary<(BytecodeFunction, int), Selection> Resolves,
        Dictionary<(BytecodeFunction, int), Selection> Invokes, Dictionary<(BytecodeFunction, int), BytecodeFunction> Loads,
        Dictionary<object, BytecodeFunction> Targets);

    internal Selection AtResolve(BytecodeFunction owner, int offset) => Volatile.Read(ref _verified)!.Resolves[(owner, offset)];
    internal Selection AtInvoke(BytecodeFunction owner, int offset) => Volatile.Read(ref _verified)!.Invokes[(owner, offset)];
    internal BytecodeFunction? AtLoad(BytecodeFunction owner, int offset) =>
        Volatile.Read(ref _verified)?.Loads.GetValueOrDefault((owner, offset));
    internal BytecodeFunction? LiveTarget(object? token) =>
        token == null ? null : Volatile.Read(ref _verified)?.Targets.GetValueOrDefault(token);

    internal void Verify(BytecodeModule module)
    {
        if (Groups.Count is 0 or > MaxRows || Sites.Count is 0 or > MaxRows || Loads.Count > MaxRows) throw Invalid();
        var fs = module.Functions;
        var membership = new Dictionary<int, int>();
        int lastEnd = 0;
        for (int g = 0; g < Groups.Count; g++)
        {
            var group = Groups[g];
            if (group.Start < lastEnd || group.Count <= 0 || group.Start > fs.Length - group.Count ||
                (group.LinkPrefix.Length == 0 && (Groups.Count != 1 || group.Start != 0 || group.Count != fs.Length)) ||
                group.LinkPrefix.Length != 0 && (!group.LinkPrefix.StartsWith("$module_", StringComparison.Ordinal) ||
                    !group.LinkPrefix.EndsWith('_')) ||
                BytecodeVerifier.MathHookUtf8.GetByteCount(group.LinkPrefix) > TaggedReferenceProofs.MaxKeyBytes) throw Invalid();
            lastEnd = group.Start + group.Count;
            for (int f = group.Start; f < lastEnd; f++) membership.Add(f, g);
        }

        var offsets = new HashSet<TaggedLocation>();
        var resolves = new HashSet<TaggedLocation>();
        var invokes = new HashSet<TaggedLocation>();
        for (int f = 0; f < fs.Length; f++)
        {
            var code = fs[f].Instructions;
            for (int at = 0; at < code.Length; at += OpcodeFormats.InstructionSize(code[at]))
            {
                var location = new TaggedLocation(f, at);
                switch (code[at])
                {
                    case Opcodes.ResolveTypedDotTag: resolves.Add(location); break;
                    case Opcodes.InvokeTypedDotTag: invokes.Add(location); break;
                    case Opcodes.LoadFunc: offsets.Add(location); break;
                }
                if (resolves.Count > MaxRows || invokes.Count > MaxRows) throw Invalid();
            }
        }

        var byResolve = new Dictionary<(BytecodeFunction, int), Selection>();
        var byInvoke = new Dictionary<(BytecodeFunction, int), Selection>();
        var byLoad = new Dictionary<(BytecodeFunction, int), BytecodeFunction>();
        var callableTargets = new Dictionary<object, BytecodeFunction>(ReferenceEqualityComparer.Instance);
        var getterOwners = new HashSet<int>();
        var usedGroups = new HashSet<int>();
        foreach (var site in Sites)
        {
            var loc = site.Resolve;
            if (!resolves.Remove(loc) || !invokes.Remove(new(loc.Function, site.InvokeOffset)) || site.InvokeOffset <= loc.Offset)
                throw Invalid();
            var owner = fs[loc.Function];
            if (loc.Offset + 1 >= owner.Instructions.Length || owner.Instructions[loc.Offset + 1] != Opcodes.LoadTemplateObject ||
                !SameGroup(loc.Function, site.Target) || !IsPublicKey(site.Key)) throw Invalid();
            var body = fs[site.Target];
            if (!IsTarget(body) || !(site.Getter ? body.Name.EndsWith("::get:" + site.Key, StringComparison.Ordinal)
                    && body.ParameterCount == 1 && !body.IsAsync && !body.IsGenerator
                : body.Name.EndsWith("::" + site.Key, StringComparison.Ordinal))) throw Invalid();
            usedGroups.Add(membership[loc.Function]);
            if (site.Getter) getterOwners.Add(site.Target);
            var receipts = _receipts.GetValue(owner, _ => new()).Rows;
            Receipt receipt;
            lock (receipts)
            {
                if (!receipts.TryGetValue(loc.Offset, out receipt!)) receipts.Add(loc.Offset, receipt = new());
            }
            var selected = new Selection(body, site.Key, site.Getter, receipt);
            byResolve.Add((owner, loc.Offset), selected);
            byInvoke.Add((owner, site.InvokeOffset), selected);
        }
        if (resolves.Count != 0 || invokes.Count != 0 || usedGroups.Count != Groups.Count) throw Invalid();
        foreach (var load in Loads)
        {
            var loc = load.Site;
            if (!getterOwners.Contains(loc.Function) || !SameGroup(loc.Function, load.Target) || !offsets.Remove(loc)) throw Invalid();
            var owner = fs[loc.Function];
            var body = fs[load.Target];
            var selector = owner.StringConstants[System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(owner.Instructions.AsSpan(loc.Offset + 1))];
            var prefix = Groups[membership[loc.Function]].LinkPrefix;
            // Ordinals are the association. The load spelling can be either
            // private linked form or the original reserved native display.
            if (!IsTarget(body) || !IsPublicKey(body.Name[(body.Name.LastIndexOf("::", StringComparison.Ordinal) + 2)..]) ||
                !(selector == body.Name || prefix.Length != 0 && prefix + selector == body.Name)) throw Invalid();
            byLoad.Add((owner, loc.Offset), body);
            callableTargets.TryAdd(body.TaggedCallableIdentity, body);
        }
        Volatile.Write(ref _verified, new(byResolve, byInvoke, byLoad, callableTargets));

        bool SameGroup(int a, int b) => membership.TryGetValue(a, out int left) &&
            membership.TryGetValue(b, out int right) && left == right;
    }

    private static bool IsTarget(BytecodeFunction body) => body.Instructions.Length > 0 &&
        body.LocalCount >= body.ParameterCount && body.ParameterCount > 0 && body.RestParameterIndex != 0 &&
        body.Name.Contains("::", StringComparison.Ordinal) && !body.Name.EndsWith("::.ctor", StringComparison.Ordinal) &&
        !body.Name.Contains("::get:#", StringComparison.Ordinal) && !body.Name.Contains("::#", StringComparison.Ordinal) &&
        !body.Name.Contains("::sget:", StringComparison.Ordinal) && !body.Name.Contains("::sset:", StringComparison.Ordinal);

    private static bool IsPublicKey(string key) => key.Length != 0 && key[0] != '#' && !key.Contains(':') &&
        BytecodeVerifier.MathHookUtf8.GetByteCount(key) <= TaggedReferenceProofs.MaxKeyBytes;

    private static BytecodeVerificationException Invalid() => new("Invalid typed dot tag provenance");
}
