using TypeSharp.IR;

namespace TypeSharp.VM.Bytecode;

public sealed class BytecodeFunction
{
    public string Name { get; }
    // Detached identity for genuine managed references consumed by String.
    private object? _stringCallableIdentity;
    private object? _taggedCallableIdentity;
    internal object TaggedCallableIdentity => LazyInitializer.EnsureInitialized(ref _taggedCallableIdentity);
    internal object GetStringCallableIdentity() => LazyInitializer.EnsureInitialized(ref _stringCallableIdentity);
    internal bool MatchesStringCallableIdentity(object? identity) =>
        identity != null && ReferenceEquals(identity, Volatile.Read(ref _stringCallableIdentity));
    public byte[] Instructions { get; }
    public int ParameterCount { get; }
    public int LocalCount { get; }
    public bool IsAsync { get; }
    public bool IsGenerator { get; }
    public int RestParameterIndex { get; }
    public string[] StringConstants { get; }
    public long[] IntegerConstants { get; }
    public double[] DoubleConstants { get; }
    public decimal[] DecimalConstants { get; }
    public int OperandStackCapacity { get; internal set; }
    // RT-97 method marks, read once: 0 means not read yet; bit 1 means read, the other bits the marks.
    private int _methodMarks;
    internal bool IsMarkedStaticMethod => (MethodMarks & 2) != 0;
    internal bool IsMarkedSharedNameMethod => (MethodMarks & 4) != 0;
    internal bool IsMarkedInstanceMethod => (MethodMarks & 8) != 0;
    internal bool ReadsMethodsByName => (MethodMarks & 16) != 0;
    private int MethodMarks => _methodMarks != 0 ? _methodMarks : _methodMarks = 1 |
        (Array.IndexOf(StringConstants, TypeSharp.IR.MethodOperand.Static) >= 0 ? 2 : 0) |
        (Array.IndexOf(StringConstants, TypeSharp.IR.MethodOperand.SharedName) >= 0 ? 4 : 0) |
        (Array.IndexOf(StringConstants, TypeSharp.IR.MethodOperand.Instance) >= 0 ? 8 : 0) |
        (Array.IndexOf(StringConstants, TypeSharp.IR.MethodOperand.ReadsByName) >= 0 ? 16 : 0);
    // RT-97: the parsed member operands of the constants, filled as their CALLs run.
    private MemberOperand?[]? _memberOperands;
    internal MemberOperand MemberOperandAt(int constant)
    {
        var operands = _memberOperands ?? LazyInitializer.EnsureInitialized(ref _memberOperands,
            () => new MemberOperand?[StringConstants.Length]);
        return operands[constant] ??= MemberOperand.Parse(StringConstants[constant]);
    }

    public BytecodeFunction(string name, byte[] instructions, int parameterCount, int localCount,
        bool isAsync, string[] stringConstants, long[] integerConstants, double[] doubleConstants,
        decimal[]? decimalConstants = null, int operandStackCapacity = 0, bool isGenerator = false,
        int restParameterIndex = -1)
    {
        Name = name;
        Instructions = instructions;
        ParameterCount = parameterCount;
        LocalCount = localCount;
        IsAsync = isAsync;
        IsGenerator = isGenerator;
        RestParameterIndex = restParameterIndex;
        StringConstants = stringConstants;
        IntegerConstants = integerConstants;
        DoubleConstants = doubleConstants;
        DecimalConstants = decimalConstants ?? Array.Empty<decimal>();
        OperandStackCapacity = operandStackCapacity;
    }
}

internal enum MemberOperandKind { Other, MethodValue, InterfaceRead, Apply }

// RT-97: what the CALL of a reserved member constant does, and the last method its site selected for
// a receiver class of an image.
internal sealed class MemberOperand
{
    private static readonly MemberOperand None = new(MemberOperandKind.Other, "");
    internal MemberOperandKind Kind { get; }
    internal string Member { get; }
    internal sealed record Selection(ClassMethods Image, string Type, int Ordinal);
    private Selection? _last;

    private MemberOperand(MemberOperandKind kind, string member) { Kind = kind; Member = member; }

    internal static MemberOperand Parse(string constant) =>
        MethodOperand.TryParseMethodValue(constant, out var value) ? new(MemberOperandKind.MethodValue, value)
        : MethodOperand.TryParseInterfaceRead(constant, out var read) ? new(MemberOperandKind.InterfaceRead, read)
        : MethodOperand.IsApply(constant) ? new(MemberOperandKind.Apply, "")
        : None;

    // The function ordinal of the member in the class of `type`, or -1.
    internal int Select(ClassMethods image, string type)
    {
        var last = Volatile.Read(ref _last);
        if (last != null && ReferenceEquals(last.Image, image) && ReferenceEquals(last.Type, type))
            return last.Ordinal;
        int ordinal = image.For(type).Methods.TryGetValue(Member, out int found) ? found : -1;
        Volatile.Write(ref _last, new(image, type, ordinal));
        return ordinal;
    }
}

internal readonly record struct MathHookSite(int AllocationFunction, int OpcodeOffset,
    int ValueOfFunction, int ToStringFunction, string Owner);

internal enum NumberSiteKind { None = 0, CallNumber = 1, ParseInt = 2, ParseFloat = 3, LoadNumber = 4 }

internal readonly record struct NumberCallSite(int FunctionOrdinal, int OpcodeOffset, NumberSiteKind Kind);

internal readonly record struct StringCallSite(int FunctionOrdinal, int OpcodeOffset);

// Runtime identity belongs to this row in this image, not to an executable
// entry or to its spelling. A clone or read constructs new detached seals.
internal sealed class DeclaredClassRow(int start, int count, string displayName, int ctorOrdinal)
{
    internal const int MaxRows = 16384;
    internal const int MaxDisplayBytes = 1024;
    internal int Start { get; } = start;
    internal int Count { get; } = count;
    internal string DisplayName { get; } = displayName;
    internal int CtorOrdinal { get; } = ctorOrdinal;
    internal object Identity { get; } = new();
}

public sealed class BytecodeModule
{
    internal static bool IsNativeDateStaticOperand(string name) => DateStaticOperand.IsAcquisition(name);
    internal const string NativeBigIntValueOperand = BigIntValueOperand.Acquire;
    internal const string NativeBigIntCallOperand = BigIntValueOperand.DirectCall;
    internal const string NativePromiseResolveCallOperand = PromiseResolveOperand.DirectCall;
    internal const string NativeStringValueOperand = StringValueOperand.Acquire;
    internal const string StringObjectLiteralOperand = StringValueOperand.ObjectLiteral;
    public string Name { get; }
    internal Uint8LengthOrigins? Uint8LengthOrigins { get; }
    internal Uint8SlotOrigins? Uint8SlotOrigins { get; }
    internal TaggedReferenceProofs? TaggedReferences { get; set; }
    internal TypedDotTagProofs? TypedDotTags { get; set; }
    private IReadOnlyList<DeclaredClassRow>? _declaredClasses;
    internal IReadOnlyList<DeclaredClassRow>? DeclaredClasses => _declaredClasses;
    // RT-12c: class name -> base class name (bytecode v20); null when the module needs none.
    internal ClassLineage? ClassLineage { get; set; }
    private ClassAccessors? _accessors;
    // RT-87: built once on first execution; the compare-exchange publishes a complete table.
    internal ClassAccessors Accessors => Volatile.Read(ref _accessors) ?? CreateAccessors();
    private ClassMethods? _methods;
    // RT-97: built like the accessor table.
    internal ClassMethods Methods => Volatile.Read(ref _methods) ?? CreateMethods();
    private ClassMethods CreateMethods()
    {
        Interlocked.CompareExchange(ref _methods, new ClassMethods(this), null);
        return _methods!;
    }
    private ClassAccessors CreateAccessors()
    {
        Interlocked.CompareExchange(ref _accessors, new ClassAccessors(this), null);
        return _accessors!;
    }

    internal void SetDeclaredClasses(IEnumerable<DeclaredClassRow> rows)
    {
        if (_declaredClasses != null)
            throw new InvalidOperationException("Declared class rows already installed");
        _declaredClasses = Array.AsReadOnly(rows.ToArray());
    }
    // Names of the `$module_init_*` functions in dependency order (imported modules
    // first). Set by the linker; null for a single compiled module.
    internal IReadOnlyList<string>? ModuleInitOrder { get; set; }
    public BytecodeFunction[] Functions { get; }
    public Dictionary<string, int> FunctionIndex { get; }
    internal IReadOnlyList<MathHookSite> MathHookSites { get; }
    internal object MathIdentity { get; } = new();
    private readonly Dictionary<BytecodeFunction, int>? _mathOrdinals;
    internal IReadOnlyList<NumberCallSite> NumberCallSites { get; }
    internal object NumberIdentity { get; } = new();
    private readonly Dictionary<BytecodeFunction, int>? _numberOrdinals;
    internal IReadOnlyList<StringCallSite> StringCallSites { get; }
    private readonly Dictionary<BytecodeFunction, int>? _stringOrdinals;

    public BytecodeModule(string name, BytecodeFunction[] functions) : this(name, functions, []) { }

    internal BytecodeModule(string name, BytecodeFunction[] functions, IReadOnlyList<MathHookSite> mathHookSites)
        : this(name, functions, mathHookSites, []) { }

    internal BytecodeModule(string name, BytecodeFunction[] functions, IReadOnlyList<MathHookSite> mathHookSites,
        IReadOnlyList<NumberCallSite> numberCallSites)
        : this(name, functions, mathHookSites, numberCallSites, []) { }

    internal BytecodeModule(string name, BytecodeFunction[] functions, IReadOnlyList<MathHookSite> mathHookSites,
        IReadOnlyList<NumberCallSite> numberCallSites, IReadOnlyList<StringCallSite> stringCallSites,
        IReadOnlyList<Uint8LengthGroup>? lengthGroups = null, IReadOnlyList<Uint8LengthDeclaration>? lengthDeclarations = null,
        IReadOnlyList<Uint8LengthSite>? lengthSites = null, Uint8SlotTables? slotTables = null)
    {
        if (lengthGroups != null && lengthDeclarations != null && lengthSites != null)
            Uint8LengthOrigins = new Uint8LengthOrigins(this, lengthGroups, lengthDeclarations, lengthSites);
        if (slotTables != null) Uint8SlotOrigins = new(this, slotTables);
        StringCallSites = Array.AsReadOnly(stringCallSites.ToArray());
        if (StringCallSites.Count > 0)
        {
            _stringOrdinals = new Dictionary<BytecodeFunction, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < functions.Length; i++)
                if (!_stringOrdinals.TryAdd(functions[i], i))
                    throw new BytecodeVerificationException("Ambiguous String site function identity");
        }
        NumberCallSites = Array.AsReadOnly(numberCallSites.ToArray());
        if (NumberCallSites.Count > 0)
        {
            _numberOrdinals = new Dictionary<BytecodeFunction, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < functions.Length; i++)
                if (!_numberOrdinals.TryAdd(functions[i], i))
                    throw new BytecodeVerificationException("Ambiguous Number site function identity");
        }
        MathHookSites = Array.AsReadOnly(mathHookSites.ToArray());
        if (MathHookSites.Count > 0)
        {
            _mathOrdinals = new Dictionary<BytecodeFunction, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < functions.Length; i++)
                _mathOrdinals.TryAdd(functions[i], i);
        }
        Name = name;
        Functions = functions;
        FunctionIndex = new Dictionary<string, int>();

        for (int i = 0; i < functions.Length; i++)
            FunctionIndex[functions[i].Name] = i;
    }

    internal bool IsDirectStringCall(BytecodeFunction function, int offset)
    {
        if (_stringOrdinals == null || !_stringOrdinals.TryGetValue(function, out int ordinal) ||
            (uint)ordinal >= (uint)Functions.Length || !ReferenceEquals(Functions[ordinal], function))
            return false;

        int lo = 0, hi = StringCallSites.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            var site = StringCallSites[mid];
            int order = site.FunctionOrdinal.CompareTo(ordinal);
            if (order == 0) order = site.OpcodeOffset.CompareTo(offset);
            if (order == 0) return true;
            if (order < 0) lo = mid + 1; else hi = mid - 1;
        }
        return false;
    }

    internal NumberSiteKind GetNumberCallKind(BytecodeFunction function, int offset)
    {
        if (_numberOrdinals == null || !_numberOrdinals.TryGetValue(function, out int ordinal) ||
            !ReferenceEquals(Functions[ordinal], function))
            return NumberSiteKind.None;

        int lo = 0, hi = NumberCallSites.Count - 1;
        while (lo <= hi)
        {
            int mid = lo + (hi - lo) / 2;
            var row = NumberCallSites[mid];
            int order = row.FunctionOrdinal.CompareTo(ordinal);
            if (order == 0) order = row.OpcodeOffset.CompareTo(offset);
            if (order == 0) return row.Kind;
            if (order < 0) lo = mid + 1; else hi = mid - 1;
        }
        return NumberSiteKind.None;
    }

    internal bool TryGetMathHookSite(BytecodeFunction function, int offset, out MathHookSite site)
    {
        if (_mathOrdinals != null && _mathOrdinals.TryGetValue(function, out int ordinal) &&
            ReferenceEquals(Functions[ordinal], function))
        {
            int lo = 0, hi = MathHookSites.Count - 1;
            while (lo <= hi)
            {
                int mid = lo + (hi - lo) / 2;
                var row = MathHookSites[mid];
                int order = row.AllocationFunction.CompareTo(ordinal);
                if (order == 0) order = row.OpcodeOffset.CompareTo(offset);
                if (order == 0)
                {
                    site = row;
                    return true;
                }
                if (order < 0) lo = mid + 1; else hi = mid - 1;
            }
        }
        site = default;
        return false;
    }
}

public sealed class BytecodeCompilationException : Exception
{
    public BytecodeCompilationException(string message) : base(message) { }
    public BytecodeCompilationException(string message, Exception inner) : base(message, inner) { }
}

public static class BytecodeCompiler
{
    // ────────────────────────────────────────────────────────
    //  Compile entry point
    // ────────────────────────────────────────────────────────

    public static BytecodeModule Compile(ModuleIR module)
    {
        var functions = new BytecodeFunction[module.Functions.Count];
        var sites = new List<MathHookSite>();
        var numberSites = new List<NumberCallSite>();
        var stringSites = new List<StringCallSite>();
        var taggedPositions = new Dictionary<Instruction, TaggedLocation>(ReferenceEqualityComparer.Instance);
        var taggedLookups = new List<(TaggedLocation Site, TaggedReferenceIR Proof)>();
        var taggedLoads = new List<TaggedLoad>();
        var dotResolves = new List<(TaggedLocation Site, TypedDotTagIR Proof)>();
        var dotInvokes = new Dictionary<Instruction, TaggedLocation>(ReferenceEqualityComparer.Instance);
        var dotLoads = new List<TaggedLoad>();
        var taggedProducers = module.Functions.SelectMany(f => f.Blocks).SelectMany(b => b.Instructions)
            .Select(i => i.TaggedReference?.Allocation).OfType<Instruction>().ToHashSet(ReferenceEqualityComparer.Instance);
        var lengthDeclarations = new List<Uint8LengthDeclaration>();
        var lengthSites = new List<Uint8LengthSite>();
        var lengthOrdinals = new Dictionary<Uint8LengthClassIR, int>(ReferenceEqualityComparer.Instance);
        var slotDeclarations = new List<Uint8SlotDeclaration>();
        var slotSites = new List<Uint8SlotSite>();
        var slotOrdinals = new Dictionary<Uint8SlotClassIR, int>(ReferenceEqualityComparer.Instance);
        var supportedSlots = new Dictionary<Uint8SlotClassIR, bool>(ReferenceEqualityComparer.Instance);
        Dictionary<FunctionIR, int>? ordinals = null;
        if (module.DeclaredClasses.Count != 0 || module.Functions.Any(f => f.Blocks.Any(b => b.Instructions.Any(i => i.MathHooks != null || i.Uint8LengthClass != null || i.Uint8SlotClass != null || i.TaggedReference != null || i.TaggedCallableTarget != null || i.TypedDotTag != null))))
        {
            ordinals = new Dictionary<FunctionIR, int>(ReferenceEqualityComparer.Instance);
            for (int i = 0; i < module.Functions.Count; i++)
                if (!ordinals.TryAdd(module.Functions[i], i))
                    ordinals[module.Functions[i]] = -1;
        }

        int RegisterLengthDeclaration(Uint8LengthClassIR proof)
        {
            var path = new List<Uint8LengthClassIR>();
            var cursor = proof;
            while (cursor != null && BytecodeVerifier.IsMathHookOwner(cursor.Owner) &&
                !lengthOrdinals.ContainsKey(cursor))
            {
                path.Add(cursor);
                cursor = cursor.Base;
            }
            int parent = cursor == null ? Uint8LengthOrigins.NoBase :
                lengthOrdinals.GetValueOrDefault(cursor, Uint8LengthOrigins.OpaqueBase);
            for (int i = path.Count - 1; i >= 0; --i)
            {
                var item = path[i];
                int target = item.OwnGetter == null ? -1 : ordinals!.GetValueOrDefault(item.OwnGetter, -1);
                if (item.OwnGetter != null && target < 0)
                    throw new BytecodeCompilationException("Lost exact length accessor IR identity");
                if (lengthDeclarations.Count >= Uint8LengthOrigins.MaxRows)
                    throw new BytecodeCompilationException("Too many Uint8Array length declarations");
                int id = lengthDeclarations.Count;
                var kind = target >= 0 ? Uint8LengthDescriptor.Getter :
                    item.Barrier ? Uint8LengthDescriptor.Barrier : Uint8LengthDescriptor.Absent;
                lengthDeclarations.Add(new Uint8LengthDeclaration(0, item.Owner,
                    parent == Uint8LengthOrigins.NoBase && item.OpaqueBase ? Uint8LengthOrigins.OpaqueBase : parent,
                    kind, target, false));
                lengthOrdinals.Add(item, id);
                parent = id;
            }
            return parent;
        }

        int RegisterSlotDeclaration(Uint8SlotClassIR proof)
        {
            var path = new List<Uint8SlotClassIR>();
            var current = proof;
            while (current != null && !supportedSlots.ContainsKey(current))
            {
                path.Add(current);
                current = current.Base;
            }

            bool supported = current == null || supportedSlots[current];
            for (int i = path.Count - 1; i >= 0; i--)
            {
                supported = supported && BytecodeVerifier.IsMathHookOwner(path[i].Owner);
                supportedSlots.Add(path[i], supported);
            }
            if (!supportedSlots[proof]) return -1;

            // Do not emit unused ancestor rows for an unsupported child, but
            // memoize that child's result and the validated parent independently.
            path.Clear();
            for (current = proof; current != null && !slotOrdinals.ContainsKey(current); current = current.Base)
                path.Add(current);
            int parent = current != null ? slotOrdinals[current] : -1;
            int Target(FunctionIR? fn) => fn == null ? -1 : ordinals!.TryGetValue(fn, out int target) && target >= 0
                ? target : throw new BytecodeCompilationException("Lost exact Uint8Array slot IR identity");

            for (int i = path.Count - 1; i >= 0; i--)
            {
                var item = path[i];
                if (slotDeclarations.Count >= Uint8LengthOrigins.MaxRows)
                    throw new BytecodeCompilationException("Too many Uint8Array slot declarations");
                int id = slotDeclarations.Count;
                slotDeclarations.Add(new(0, item.Owner, parent, item.Fields, item.Barriers, Target(item.ValueOf),
                    Target(item.ToStringMethod), 0));
                slotOrdinals.Add(item, id);
                parent = id;
            }
            return parent;
        }

        bool HasSupportedLengthOwners(Uint8LengthClassIR proof)
        {
            for (var current = proof; current != null; current = current.Base)
            {
                if (!BytecodeVerifier.IsMathHookOwner(current.Owner)) return false;
                if (current.OwnGetter != null) return true;
            }
            return false;
        }

        for (int i = 0; i < module.Functions.Count; i++)
        {
            int allocationFunction = i;
            void Record(Instruction instruction, int offset)
            {
                var location = new TaggedLocation(allocationFunction, offset);
                if (instruction.TypedDotTag is { } dot) dotResolves.Add((location, dot));
                if (instruction.Opcode == TaggedIROpcodes.InvokeTypedDotTag) dotInvokes.Add(instruction, location);
                if (instruction.TypedDotGetterLoad is { } load)
                    dotLoads.Add(new(location, ordinals![load]));
                if (taggedProducers.Contains(instruction)) taggedPositions.Add(instruction, location);
                if (instruction.TaggedReference is { } reference) taggedLookups.Add((location, reference));
                if (instruction.TaggedCallableTarget is { } callable)
                    taggedLoads.Add(new(location, ordinals!.GetValueOrDefault(callable, -1)));

                if (instruction.NumberSite != TypeSharp.IR.NumberSiteKind.None)
                {
                    var kind = (NumberSiteKind)instruction.NumberSite;
                    if (numberSites.Count >= BytecodeVerifier.MaxNumberSiteEntries ||
                        instruction.Opcode != (kind == NumberSiteKind.LoadNumber ? Opcode.LoadFunc : Opcode.Call) ||
                        BytecodeVerifier.NumberSiteSelector(kind) is not string selector ||
                        instruction.OperandObject is not string operand || !string.Equals(operand, selector, StringComparison.Ordinal))
                        throw new BytecodeCompilationException("Invalid Number site instruction");
                    numberSites.Add(new NumberCallSite(allocationFunction, offset, kind));
                }
                if (instruction.IsDirectNativeString)
                {
                    if (stringSites.Count >= BytecodeVerifier.MaxStringSiteEntries ||
                        instruction.Opcode != Opcode.Call || instruction.OperandObject is not "String")
                        throw new BytecodeCompilationException("Invalid String site instruction");
                    stringSites.Add(new StringCallSite(allocationFunction, offset));
                }
                if (instruction.Uint8LengthClass is { EffectiveGetter: { } getter } length &&
                    HasSupportedLengthOwners(length))
                {
                    if (lengthSites.Count >= Uint8LengthOrigins.MaxRows || instruction.Opcode != Opcode.NewObject ||
                        instruction.OperandObject is not string type || type != length.Owner ||
                        !ordinals!.TryGetValue(getter, out int target) || target < 0)
                        throw new BytecodeCompilationException("Invalid Uint8Array length acquisition proof");
                    int declaration = RegisterLengthDeclaration(length);
                    lengthSites.Add(new Uint8LengthSite(allocationFunction, offset, declaration, target));
                }
                if (instruction.Uint8SlotClass is { } slot)
                {
                    if (slotSites.Count >= Uint8LengthOrigins.MaxRows || instruction.Opcode != Opcode.NewObject ||
                        instruction.OperandObject is not string slotOwner || slotOwner != slot.Owner)
                        throw new BytecodeCompilationException("Invalid Uint8Array slot acquisition proof");
                    int declaration = RegisterSlotDeclaration(slot);
                    if (declaration >= 0)
                        slotSites.Add(new(allocationFunction, offset, declaration));
                }
                if (instruction.MathHooks is not { } pair) return;
                if (instruction.Opcode != Opcode.NewObject || instruction.OperandObject is not string owner ||
                    owner != pair.Owner || !BytecodeVerifier.IsMathHookOwner(owner))
                    return;

                int value = pair.ValueOf == null ? -1 : ordinals!.GetValueOrDefault(pair.ValueOf, -1);
                int text = pair.Text == null ? -1 : ordinals!.GetValueOrDefault(pair.Text, -1);
                // A lost exact IR target cannot be recovered by a name lookup.
                if (value < 0 && pair.ValueOf != null || text < 0 && pair.Text != null ||
                    value == text || ordinals![module.Functions[allocationFunction]] != allocationFunction)
                    return;
                if (sites.Count >= BytecodeVerifier.MaxMathHookEntries)
                    throw new BytecodeCompilationException("Too many nominal Math hook sites");
                sites.Add(new MathHookSite(allocationFunction, offset, value, text, owner));
            }
            functions[i] = CompileFunction(module.Functions[i], Record);
        }

        var bytecode = new BytecodeModule(module.Name, functions, sites, numberSites, stringSites,
            lengthSites.Count == 0 ? null : [new Uint8LengthGroup(0, functions.Length, "")],
            lengthDeclarations, lengthSites, slotSites.Count == 0 ? null :
                new([new Uint8LengthGroup(0, functions.Length, "")], slotDeclarations, slotSites));
        if (taggedLookups.Count != 0 || taggedLoads.Count != 0)
        {
            var selection = taggedLookups.Where(x => x.Proof.Allocation.OperandObject is string owner &&
                TaggedReferenceProofs.IsManagedAllocationOperand(owner))
                .Select(x => new TaggedSelection(x.Site, taggedPositions[x.Proof.Allocation],
                    x.Proof.Members.Where(m => BytecodeVerifier.MathHookUtf8.GetByteCount(m.Key) <= TaggedReferenceProofs.MaxKeyBytes)
                        .Select(m => new TaggedMember(m.Key, ordinals!.GetValueOrDefault(m.Function, -1), m.Getter)).ToArray()))
                .Where(x => x.Members.Count != 0).ToArray();
            if (selection.Length != 0 || taggedLoads.Count != 0)
                bytecode.TaggedReferences = new([new(0, functions.Length, "")], selection, taggedLoads);
        }
        if (dotResolves.Count != 0)
            bytecode.TypedDotTags = new([new(0, functions.Length, "")],
                dotResolves.Select(x => new TypedDotSite(x.Site, dotInvokes[x.Proof.Invoke].Offset,
                    ordinals![x.Proof.Target], x.Proof.Key, x.Proof.Getter)).ToArray(), dotLoads);
        if (module.DeclaredClasses.Count != 0)
            bytecode.SetDeclaredClasses(module.DeclaredClasses.Select(row =>
            {
                if (row.Constructor is not { } body)
                    return new DeclaredClassRow(0, functions.Length, row.DisplayName, -1);
                int ordinal = ordinals!.GetValueOrDefault(body, -1);
                if (ordinal < 0 || body.Parameters.Count == 0 || body.Parameters[0].Name != "this")
                    throw new BytecodeCompilationException("Lost ordinary declaration constructor identity or receiver");
                return new DeclaredClassRow(0, functions.Length, row.DisplayName, ordinal);
            }));
        if (module.ClassBases != null)
            bytecode.ClassLineage = new ClassLineage(module.ClassBases.Select(row => new ClassBaseRow(row.Name, row.Base)));
        BytecodeVerifier.Verify(bytecode);
        return bytecode;
    }

    public static BytecodeFunction CompileFunction(FunctionIR function) => CompileFunction(function, null);

    private static BytecodeFunction CompileFunction(FunctionIR function, Action<Instruction, int>? recordSite)
    {
        var writer = new BytecodeWriter();

        var stringConstants = CollectStringConstants(function);
        if (function.AccessorMark is { } mark)
            stringConstants = [.. stringConstants, mark];
        if (function.IsStaticMethod)
            stringConstants = [.. stringConstants, MethodOperand.Static];
        if (function.IsSharedNameMethod)
            stringConstants = [.. stringConstants, MethodOperand.SharedName];
        if (function.IsInstanceMethod)
            stringConstants = [.. stringConstants, MethodOperand.Instance];
        if (function.ReadsMethodsByName)
            stringConstants = [.. stringConstants, MethodOperand.ReadsByName];
        if (function.ClassTable is { } classes)
            stringConstants = [MethodOperand.ClassTable, .. classes];
        var intConstants = Array.Empty<long>();
        var doubleConstants = Array.Empty<double>();
        var decimalConstants = CollectDecimalConstants(function);

        var blockStarts = new Dictionary<int, int>();
        var generatorEnters = new Dictionary<int, int>();

        foreach (var block in function.Blocks)
        {
            blockStarts[block.Id] = writer.Position;
            foreach (var instr in block.Instructions)
            {
                if (instr.Opcode == Opcode.GEnter)
                    generatorEnters.Add(block.Id, writer.Position);
                if (instr.Opcode == Opcode.NewObject || instr.TaggedReference != null || instr.TaggedCallableTarget != null ||
                    instr.TypedDotTag != null || instr.TypedDotGetterLoad != null ||
                    instr.Opcode == TaggedIROpcodes.InvokeTypedDotTag ||
                    instr.MathHooks != null || instr.Uint8LengthClass != null || instr.Uint8SlotClass != null || instr.NumberSite != TypeSharp.IR.NumberSiteKind.None || instr.IsDirectNativeString)
                    recordSite?.Invoke(instr, writer.Position);
                EmitInstruction(writer, instr);
            }
        }

        var bytecode = writer.ToArray();
        PatchBranchTargets(bytecode, blockStarts, generatorEnters);

        var compiled = new BytecodeFunction(
            function.Name,
            bytecode,
            function.Parameters.Count,
            function.LocalCount,
            function.IsAsync,
            stringConstants,
            intConstants,
            doubleConstants,
            decimalConstants,
            ComputeMaxStackDepth(function),
            function.IsGenerator,
            function.Parameters.FindIndex(p => p.IsRest));
        if (bytecode.Length > 0 && bytecode[0] == Opcodes.GStart)
            compiled.OperandStackCapacity = Math.Max(1, BytecodeVerifier.VerifyStructuredGenerator(compiled));
        if (function.HasOptionalChain)
            ChainDepthVerifier.Verify(compiled);
        return compiled;
    }

    // ────────────────────────────────────────────────────────
    //  Stack depth analysis
    // ────────────────────────────────────────────────────────

    private static int ComputeMaxStackDepth(FunctionIR function)
    {
        // Conservative linear scan: walk all blocks tracking peak depth.
        // Each block is analyzed independently starting from depth 0
        // (safe upper bound since blocks may be reached from different depths).
        int maxDepth = 0;

        foreach (var block in function.Blocks)
        {
            int currentDepth = 0;
            foreach (var instr in block.Instructions)
            {
                int delta = StackDelta(instr);
                currentDepth += delta;
                if (currentDepth > maxDepth)
                    maxDepth = currentDepth;
            }
        }

        return Math.Max(maxDepth + 4, 256); // small safety margin
    }

    private static int StackDelta(Instruction instr) => instr.Opcode switch
    {
        // Pushes
        Opcode.LoadConst_I32 or Opcode.LoadConst_I64 or Opcode.LoadConst_U64 or
        Opcode.LoadConst_BigInt or Opcode.LoadConst_F32 or Opcode.LoadConst_F64 or
        Opcode.LoadConst_Decimal or Opcode.LoadTemplateText or Opcode.LoadTemplateObject or Opcode.LoadConst_String or Opcode.LoadConst_Regex or Opcode.LoadConst_Bool or
        Opcode.LoadConst_Null or Opcode.LoadConst_Void or
        Opcode.LoadLocal or Opcode.LoadArg or Opcode.LoadThis or Opcode.LoadInvocationReceiver or
        Opcode.LoadField or Opcode.LoadGlobal or
        Opcode.LoadFunc => 1,

        Opcode.CopyObjectFields => -2,
        Opcode.LoadElement => -1, // pop obj + index, push value
        Opcode.EnumerateKeys => 0, // pop value, push keys array
        Opcode.IterableValues => 0, // pop iterable, push materialized value array
        IterIROpcodes.Op => 0, // pop iterator/source, push result
        Opcode.ArraySliceFrom => 0, // pop source, push copied suffix
        Opcode.ObjectRest or Opcode.ObjectRestComputed => -instr.Operand0, // source + N keys -> object
        Opcode.NormalizeObjectRestKey => -1,
        Opcode.LoadObjectRestKey => -2,
        Opcode.ArrayAppend or Opcode.ArrayAppendSpread => -2, // duplicated target + value; original array remains
        Opcode.NewGenerator => 0, // legacy: pop yielded array, push generator
        Opcode.Yield => -1, // pop yielded value; resume object receives it out-of-band
        Opcode.NewMap => 1,

        // NewArray: pops N (operand0) elements, pushes 1 array
        Opcode.NewArray => 1 - instr.Operand0,
        // NewObject: pops args (operand1), pushes 1 result
        Opcode.NewObject or DeclaredClassIROpcodes.New => 1 - instr.Operand1,
        DeclaredClassIROpcodes.Test or ClassLineageIROpcodes.Test or NullishReceiverIROpcodes.Check => 0,
        Opcode.Add_I32 or Opcode.Sub_I32 or Opcode.Mul_I32 or Opcode.Div_I32 or Opcode.Mod_I32 or
        Opcode.Add_I64 or Opcode.Sub_I64 or Opcode.Mul_I64 or Opcode.Div_I64 or Opcode.Mod_I64 or
        Opcode.Add_U64 or Opcode.Sub_U64 or Opcode.Mul_U64 or Opcode.Div_U64 or Opcode.Mod_U64 or
        Opcode.Add_F32 or Opcode.Sub_F32 or Opcode.Mul_F32 or Opcode.Div_F32 or
        Opcode.Add_F64 or Opcode.Sub_F64 or Opcode.Mul_F64 or Opcode.Div_F64 or Opcode.Pow_F64 or
        Opcode.Add_Decimal or Opcode.Sub_Decimal or Opcode.Mul_Decimal or Opcode.Div_Decimal or Opcode.Mod_Decimal or
        Opcode.And_I32 or Opcode.And_I64 or Opcode.And_U64 or
        Opcode.Or_I32 or Opcode.Or_I64 or Opcode.Or_U64 or
        Opcode.Xor_I32 or Opcode.Xor_I64 or Opcode.Xor_U64 or
        Opcode.Shl_I32 or Opcode.Shl_I64 or Opcode.Shl_U64 or
        Opcode.Shr_I32 or Opcode.Shr_I64 or Opcode.Shr_U64 or
        Opcode.CmpEq_I32 or Opcode.CmpNe_I32 or Opcode.CmpLt_I32 or Opcode.CmpLe_I32 or Opcode.CmpGt_I32 or Opcode.CmpGe_I32 or
        Opcode.CmpEq_I64 or Opcode.CmpNe_I64 or Opcode.CmpLt_I64 or Opcode.CmpLe_I64 or Opcode.CmpGt_I64 or Opcode.CmpGe_I64 or
        Opcode.CmpEq_U64 or Opcode.CmpNe_U64 or Opcode.CmpLt_U64 or Opcode.CmpLe_U64 or Opcode.CmpGt_U64 or Opcode.CmpGe_U64 or
        Opcode.CmpEq_F32 or Opcode.CmpNe_F32 or Opcode.CmpLt_F32 or Opcode.CmpLe_F32 or Opcode.CmpGt_F32 or Opcode.CmpGe_F32 or
        Opcode.CmpEq_F64 or Opcode.CmpNe_F64 or Opcode.CmpLt_F64 or Opcode.CmpLe_F64 or Opcode.CmpGt_F64 or Opcode.CmpGe_F64 or
        Opcode.CmpEq_Decimal or Opcode.CmpNe_Decimal or Opcode.CmpLt_Decimal or Opcode.CmpLe_Decimal or Opcode.CmpGt_Decimal or Opcode.CmpGe_Decimal or
        Opcode.CmpEq_Any or Opcode.CmpNe_Any or Opcode.CmpStrictEq_Any or Opcode.CmpStrictNe_Any or
        Opcode.And_Bool or Opcode.Or_Bool or
        Opcode.ConcatString or OrdinaryPlusIR.Add or DynNumericIR.Binary => -1,
        DynNumericIR.Unary => 0,

        // Store operations
        Opcode.StoreLocal or Opcode.StoreGlobal => -1, // pop value
        Opcode.StoreField => -2, // pop value + obj
        Opcode.StoreElement => -3, // pop value + index + obj
        Opcode.Pop or Opcode.Return => -1,

        // Dup: push 1
        Opcode.Dup => 1,

        // Call: -(argCount + 1) + 1 = -argCount
        Opcode.Call or Opcode.CallTemplateMethod or Opcode.CallVirt => -(instr.Operand1),
        Opcode.CheckTemplateReceiver => 0,
        Opcode.CallTemplateValue or Opcode.CallDynamic => -(instr.Operand1),
        TaggedIROpcodes.ResolveTemplateReference => 0,
        TaggedIROpcodes.CallTemplateReference => -instr.Operand0 - 1,
        TaggedIROpcodes.ResolveTypedDotTag => 2,
        TaggedIROpcodes.InvokeTypedDotTag => -instr.Operand0 - 2,
        Opcode.GCallMember => -2,
        Opcode.GReturn => -1,
        Opcode.CallDynamicArray => -1, // pop callee + args array, push result

        // Return
        Opcode.ReturnVoid => 0,

        // Branch/flow: neutral
        Opcode.Branch => 0,
        Opcode.BranchTrue or Opcode.BranchFalse => -1,

        // Exception
        Opcode.Throw => -1,
        Opcode.EnterTry or Opcode.LeaveTry => 0,

        // Misc
        Opcode.Nop => 0,
        Opcode.NullCheck => 1, // peek + push
        Opcode.TypeCheck => 1, // peek + push

        // Delete
        Opcode.HasFieldLiteral => instr.IsOrdinaryIn ? -1 : 0,
        // Leave the legacy stack capacity estimate unchanged for A8/A9.
        Opcode.DeleteField => instr.AllowOrdinaryOwnDelete ? 0 : -1,
        Opcode.DeleteIndex => instr.AllowOrdinaryOwnDelete ? -1 : -2,

        _ => 0,
    };

    // ────────────────────────────────────────────────────────
    //  Emit single instruction
    // ────────────────────────────────────────────────────────

    private static void EmitInstruction(BytecodeWriter writer, Instruction instr)
    {
        switch (instr.Opcode)
        {
            // ── Nop ──
            case Opcode.Nop:
                writer.Write(Opcodes.Nop);
                break;

            // ── Load constants ──
            case Opcode.LoadConst_I32:
                writer.Write(Opcodes.LoadConstI32);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadConst_I64:
                writer.Write(Opcodes.LoadConstI64);
                writer.WriteInt64(Convert.ToInt64(instr.OperandObject ?? instr.Operand0));
                break;
            case Opcode.LoadConst_U64:
                writer.Write(Opcodes.LoadConstU64);
                writer.WriteUInt64(Convert.ToUInt64(instr.OperandObject ?? 0UL));
                break;
            case Opcode.LoadConst_BigInt:
                writer.Write(Opcodes.LoadConstBigInt);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadConst_F32:
                writer.Write(Opcodes.LoadConstF32);
                writer.WriteFloat(Convert.ToSingle(instr.OperandObject ?? 0f));
                break;
            case Opcode.LoadConst_F64:
                writer.Write(Opcodes.LoadConstF64);
                writer.WriteDouble(Convert.ToDouble(instr.OperandObject ?? 0.0));
                break;
            case Opcode.LoadTemplateText:
            case Opcode.LoadTemplateObject:
                writer.Write(instr.Opcode == Opcode.LoadTemplateObject ? Opcodes.LoadTemplateObject : Opcodes.LoadTemplateText);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.CheckTemplateReceiver:
                writer.Write(Opcodes.CheckTemplateReceiver);
                writer.WriteInt32(instr.OperandObject == null ? -1 : instr.Operand0);
                break;
            case Opcode.CallTemplateMethod:
                writer.Write(Opcodes.CallTemplateMethod);
                writer.WriteInt32(instr.Operand0);
                writer.WriteInt32(instr.Operand1);
                break;
            case TaggedIROpcodes.ResolveTypedDotTag:
                writer.Write(Opcodes.ResolveTypedDotTag);
                break;
            case TaggedIROpcodes.InvokeTypedDotTag:
                writer.Write(Opcodes.InvokeTypedDotTag);
                writer.WriteInt32(instr.Operand0);
                break;
            case TaggedIROpcodes.ResolveTemplateReference:
                writer.Write(Opcodes.ResolveTemplateReference);
                writer.WriteInt32(instr.Operand0);
                break;
            case TaggedIROpcodes.CallTemplateReference:
                writer.Write(Opcodes.CallTemplateReference);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.CallTemplateValue:
                writer.Write(Opcodes.CallTemplateValue);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadConst_String:
                writer.Write(Opcodes.LoadConstString);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadConst_Regex:
                writer.Write(Opcodes.LoadConstRegex);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadConst_Bool:
                writer.Write(Opcodes.LoadConstBool);
                writer.Write(instr.Operand0 != 0 ? (byte)1 : (byte)0);
                break;
            case Opcode.LoadConst_Null:
                writer.Write(Opcodes.LoadConstNull);
                break;
            case Opcode.LoadConst_Void:
                writer.Write(Opcodes.LoadConstVoid);
                break;

            // ── Variables ──
            case Opcode.LoadLocal:
                writer.Write(Opcodes.LoadLocal);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.StoreLocal:
                writer.Write(Opcodes.StoreLocal);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadArg:
                writer.Write(Opcodes.LoadArg);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadThis:
                writer.Write(Opcodes.LoadThis);
                break;
            case Opcode.LoadInvocationReceiver:
                writer.Write(Opcodes.LoadInvocationReceiver);
                break;
            case Opcode.HasFieldLiteral when instr.IsOrdinaryIn:
                writer.Write(Opcodes.HasOrdinaryIn);
                break;
            case Opcode.HasFieldLiteral:
                writer.Write(Opcodes.HasFieldLiteral);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadField:
                writer.Write(Opcodes.LoadField);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.StoreField:
                writer.Write(Opcodes.StoreField);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LoadGlobal:
                writer.Write(Opcodes.LoadGlobal);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.StoreGlobal:
                writer.Write(Opcodes.StoreGlobal);
                writer.WriteInt32(instr.Operand0);
                break;

            // ── I32 arithmetic ──
            case Opcode.Add_I32: writer.Write(Opcodes.AddI32); break;
            case Opcode.Sub_I32: writer.Write(Opcodes.SubI32); break;
            case Opcode.Mul_I32: writer.Write(Opcodes.MulI32); break;
            case Opcode.Div_I32: writer.Write(Opcodes.DivI32); break;
            case Opcode.Mod_I32: writer.Write(Opcodes.ModI32); break;
            case Opcode.Neg_I32: writer.Write(Opcodes.NegI32); break;

            // ── I64 arithmetic ──
            case DynNumericIR.Binary:
                writer.Write(Opcodes.DynBinary);
                writer.Write(checked((byte)instr.Operand0));
                break;
            case DynNumericIR.Unary:
                writer.Write(Opcodes.DynUnary);
                writer.Write(checked((byte)instr.Operand0));
                break;
            case OrdinaryPlusIR.Add:
                writer.Write(Opcodes.AddOrdinaryPlus);
                writer.Write(checked((byte)instr.Operand0));
                break;
            case Opcode.Add_I64: writer.Write(Opcodes.AddI64); break;
            case Opcode.Sub_I64: writer.Write(Opcodes.SubI64); break;
            case Opcode.Mul_I64: writer.Write(Opcodes.MulI64); break;
            case Opcode.Div_I64: writer.Write(Opcodes.DivI64); break;
            case Opcode.Mod_I64: writer.Write(Opcodes.ModI64); break;
            case Opcode.Neg_I64: writer.Write(Opcodes.NegI64); break;

            // ── U64 arithmetic ──
            case Opcode.Add_U64: writer.Write(Opcodes.AddU64); break;
            case Opcode.Sub_U64: writer.Write(Opcodes.SubU64); break;
            case Opcode.Mul_U64: writer.Write(Opcodes.MulU64); break;
            case Opcode.Div_U64: writer.Write(Opcodes.DivU64); break;
            case Opcode.Mod_U64: writer.Write(Opcodes.ModU64); break;

            // ── F64 arithmetic ──
            case Opcode.Add_F64: writer.Write(Opcodes.AddF64); break;
            case Opcode.Sub_F64: writer.Write(Opcodes.SubF64); break;
            case Opcode.Mul_F64: writer.Write(Opcodes.MulF64); break;
            case Opcode.Div_F64: writer.Write(Opcodes.DivF64); break;
            case Opcode.Mod_F64: writer.Write(Opcodes.ModF64); break;
            case Opcode.Neg_F64: writer.Write(Opcodes.NegF64); break;

            // ── F32 arithmetic ──
            case Opcode.Add_F32: writer.Write(Opcodes.AddF32); break;
            case Opcode.Sub_F32: writer.Write(Opcodes.SubF32); break;
            case Opcode.Mul_F32: writer.Write(Opcodes.MulF32); break;
            case Opcode.Div_F32: writer.Write(Opcodes.DivF32); break;
            case Opcode.Neg_F32: writer.Write(Opcodes.NegF32); break;

            // ── I32 bitwise ──
            case Opcode.And_I32: writer.Write(Opcodes.AndI32); break;
            case Opcode.Or_I32: writer.Write(Opcodes.OrI32); break;
            case Opcode.Xor_I32: writer.Write(Opcodes.XorI32); break;
            case Opcode.Not_I32: writer.Write(Opcodes.NotI32); break;
            case Opcode.Shl_I32: writer.Write(Opcodes.ShlI32); break;
            case Opcode.Shr_I32: writer.Write(Opcodes.ShrI32); break;

            // ── I64 bitwise ──
            case Opcode.And_I64: writer.Write(Opcodes.AndI64); break;
            case Opcode.Or_I64: writer.Write(Opcodes.OrI64); break;
            case Opcode.Xor_I64: writer.Write(Opcodes.XorI64); break;
            case Opcode.Not_I64: writer.Write(Opcodes.NotI64); break;
            case Opcode.Shl_I64: writer.Write(Opcodes.ShlI64); break;
            case Opcode.Shr_I64: writer.Write(Opcodes.ShrI64); break;
            case Opcode.And_U64: writer.Write(Opcodes.AndU64); break;
            case Opcode.Or_U64: writer.Write(Opcodes.OrU64); break;
            case Opcode.Xor_U64: writer.Write(Opcodes.XorU64); break;
            case Opcode.Not_U64: writer.Write(Opcodes.NotU64); break;
            case Opcode.Shl_U64: writer.Write(Opcodes.ShlU64); break;
            case Opcode.Shr_U64: writer.Write(Opcodes.ShrU64); break;
            case Opcode.Shr_U32: writer.Write(Opcodes.ShrU32); break;

            // ── I32 comparison ──
            case Opcode.CmpEq_I32: writer.Write(Opcodes.CmpEqI32); break;
            case Opcode.CmpNe_I32: writer.Write(Opcodes.CmpNeI32); break;
            case Opcode.CmpLt_I32: writer.Write(Opcodes.CmpLtI32); break;
            case Opcode.CmpLe_I32: writer.Write(Opcodes.CmpLeI32); break;
            case Opcode.CmpGt_I32: writer.Write(Opcodes.CmpGtI32); break;
            case Opcode.CmpGe_I32: writer.Write(Opcodes.CmpGeI32); break;

            // ── I64 comparison ──
            case Opcode.CmpEq_I64: writer.Write(Opcodes.CmpEqI64); break;
            case Opcode.CmpNe_I64: writer.Write(Opcodes.CmpNeI64); break;
            case Opcode.CmpLt_I64: writer.Write(Opcodes.CmpLtI64); break;
            case Opcode.CmpLe_I64: writer.Write(Opcodes.CmpLeI64); break;
            case Opcode.CmpGt_I64: writer.Write(Opcodes.CmpGtI64); break;
            case Opcode.CmpGe_I64: writer.Write(Opcodes.CmpGeI64); break;

            // ── U64 comparison ──
            case Opcode.CmpEq_U64: writer.Write(Opcodes.CmpEqU64); break;
            case Opcode.CmpNe_U64: writer.Write(Opcodes.CmpNeU64); break;
            case Opcode.CmpLt_U64: writer.Write(Opcodes.CmpLtU64); break;
            case Opcode.CmpLe_U64: writer.Write(Opcodes.CmpLeU64); break;
            case Opcode.CmpGt_U64: writer.Write(Opcodes.CmpGtU64); break;
            case Opcode.CmpGe_U64: writer.Write(Opcodes.CmpGeU64); break;

            // ── F64 comparison ──
            case Opcode.CmpEq_F64: writer.Write(Opcodes.CmpEqF64); break;
            case Opcode.CmpNe_F64: writer.Write(Opcodes.CmpNeF64); break;
            case Opcode.CmpLt_F64: writer.Write(Opcodes.CmpLtF64); break;
            case Opcode.CmpLe_F64: writer.Write(Opcodes.CmpLeF64); break;
            case Opcode.CmpGt_F64: writer.Write(Opcodes.CmpGtF64); break;
            case Opcode.CmpGe_F64: writer.Write(Opcodes.CmpGeF64); break;

            // ── F32 comparison ──
            case Opcode.CmpEq_F32: writer.Write(Opcodes.CmpEqF32); break;
            case Opcode.CmpNe_F32: writer.Write(Opcodes.CmpNeF32); break;
            case Opcode.CmpLt_F32: writer.Write(Opcodes.CmpLtF32); break;
            case Opcode.CmpLe_F32: writer.Write(Opcodes.CmpLeF32); break;
            case Opcode.CmpGt_F32: writer.Write(Opcodes.CmpGtF32); break;
            case Opcode.CmpGe_F32: writer.Write(Opcodes.CmpGeF32); break;

            // ── Logical ──
            case Opcode.And_Bool: writer.Write(Opcodes.AndBool); break;
            case Opcode.Or_Bool: writer.Write(Opcodes.OrBool); break;
            case Opcode.Not_Bool: writer.Write(Opcodes.NotBool); break;

            // ── Control flow ──
            case Opcode.Branch:
                writer.Write(Opcodes.Branch);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.BranchTrue:
                writer.Write(Opcodes.BranchTrue);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.BranchFalse:
                writer.Write(Opcodes.BranchFalse);
                writer.WriteInt32(instr.Operand0);
                break;

            // ── Functions ──
            case Opcode.Call:
                writer.Write(Opcodes.Call);
                writer.WriteInt32(instr.Operand0);
                writer.WriteInt32(instr.Operand1);
                break;

            case Opcode.GStart: writer.Write(Opcodes.GStart); break;
            case Opcode.GReturn: writer.Write(Opcodes.GReturn); break;
            case Opcode.GEndFinally: writer.Write(Opcodes.GEndFinally); break;
            case Opcode.GCallMember: writer.Write(Opcodes.GCallMember); break;
            case Opcode.GBlock:
            case Opcode.GEnter:
            case Opcode.GTransfer:
                writer.Write(instr.Opcode switch
                {
                    Opcode.GBlock => Opcodes.GBlock,
                    Opcode.GEnter => Opcodes.GEnter,
                    _ => Opcodes.GTransfer
                });
                writer.WriteInt32(instr.Operand0);
                writer.WriteInt32(instr.Operand1);
                break;
            case Opcode.Return: writer.Write(Opcodes.Return); break;
            case Opcode.ReturnVoid: writer.Write(Opcodes.ReturnVoid); break;

            // ── Object ──
            case DeclaredClassIROpcodes.New:
                writer.Write(Opcodes.NewDeclaredClass);
                writer.WriteInt32(instr.Operand0);
                writer.WriteInt32(instr.Operand1);
                break;
            case DeclaredClassIROpcodes.Test:
                writer.Write(Opcodes.InstanceOfDeclaredClass);
                writer.WriteInt32(instr.Operand0);
                break;
            case ClassLineageIROpcodes.Test:
                writer.Write(Opcodes.InstanceOfClass);
                writer.WriteInt32(instr.Operand0);
                break;
            case NullishReceiverIROpcodes.Check:
                writer.Write(Opcodes.CheckReceiver);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.NewObject:
                writer.Write(Opcodes.NewObject);
                writer.WriteInt32(instr.Operand0);
                writer.WriteInt32(instr.Operand1);
                break;
            case Opcode.CopyObjectFields: writer.Write(Opcodes.CopyObjectFields); break;
            case Opcode.EnumerateKeys: writer.Write(Opcodes.EnumerateKeys); break;
            case Opcode.IterableValues: writer.Write(Opcodes.IterableValues); break;
            case IterIROpcodes.Op: writer.Write(Opcodes.IterOp); writer.WriteInt32(instr.Operand0); break;
            case Opcode.ArraySliceFrom: writer.Write(Opcodes.ArraySliceFrom); writer.WriteInt32(instr.Operand0); break;
            case Opcode.ObjectRest: writer.Write(Opcodes.ObjectRest); writer.WriteInt32(instr.Operand0); break;
            case Opcode.NormalizeObjectRestKey: writer.Write(Opcodes.NormalizeObjectRestKey); break;
            case Opcode.LoadObjectRestKey: writer.Write(Opcodes.LoadObjectRestKey); break;
            case Opcode.ObjectRestComputed: writer.Write(Opcodes.ObjectRestComputed); writer.WriteInt32(instr.Operand0); break;
            case Opcode.Dup: writer.Write(Opcodes.Dup); break;
            case Opcode.Pop: writer.Write(Opcodes.Pop); break;

            // ── String ──
            case Opcode.ConcatString: writer.Write(Opcodes.ConcatString); break;

            // ── Async ──
            case Opcode.Await: writer.Write(Opcodes.Await); break;

            // ── Convert ──
            case Opcode.Conv_I32_I64: writer.Write(Opcodes.ConvI32I64); break;
            case Opcode.Conv_I64_I32: writer.Write(Opcodes.ConvI64I32); break;
            case Opcode.Conv_I32_F64: writer.Write(Opcodes.ConvI32F64); break;
            case Opcode.Conv_F64_I32: writer.Write(Opcodes.ConvF64I32); break;
            case Opcode.Conv_I32_F32: writer.Write(Opcodes.ConvI32F32); break;
            case Opcode.Conv_F32_I32: writer.Write(Opcodes.ConvF32I32); break;
            case Opcode.Conv_U64_I64: writer.Write(Opcodes.ConvU64I64); break;
            case Opcode.Conv_I64_U64: writer.Write(Opcodes.ConvI64U64); break;
            case Opcode.Conv_U64_F64: writer.Write(Opcodes.ConvU64F64); break;
            case Opcode.Conv_F64_U64: writer.Write(Opcodes.ConvF64U64); break;
            case Opcode.Conv_U64_I32: writer.Write(Opcodes.ConvU64I32); break;
            case Opcode.Conv_I32_U64: writer.Write(Opcodes.ConvI32U64); break;
            case Opcode.Conv_F32_F64: writer.Write(Opcodes.ConvF32F64); break;
            case Opcode.Conv_F64_F32: writer.Write(Opcodes.ConvF64F32); break;

            // ── Decimal arithmetic ──
            case Opcode.Add_Decimal: writer.Write(Opcodes.AddDecimal); break;
            case Opcode.Sub_Decimal: writer.Write(Opcodes.SubDecimal); break;
            case Opcode.Mul_Decimal: writer.Write(Opcodes.MulDecimal); break;
            case Opcode.Div_Decimal: writer.Write(Opcodes.DivDecimal); break;
            case Opcode.Mod_Decimal: writer.Write(Opcodes.ModDecimal); break;
            case Opcode.Neg_Decimal: writer.Write(Opcodes.NegDecimal); break;

            // ── Decimal comparison ──
            case Opcode.CmpEq_Decimal: writer.Write(Opcodes.CmpEqDecimal); break;
            case Opcode.CmpNe_Decimal: writer.Write(Opcodes.CmpNeDecimal); break;
            case Opcode.CmpLt_Decimal: writer.Write(Opcodes.CmpLtDecimal); break;
            case Opcode.CmpLe_Decimal: writer.Write(Opcodes.CmpLeDecimal); break;
            case Opcode.CmpGt_Decimal: writer.Write(Opcodes.CmpGtDecimal); break;
            case Opcode.CmpGe_Decimal: writer.Write(Opcodes.CmpGeDecimal); break;

            // ── Missing emit cases ──
            case Opcode.LoadConst_Decimal:
                writer.Write(Opcodes.LoadConstDecimal);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.CallVirt:
                writer.Write(Opcodes.CallVirt);
                writer.WriteInt32(instr.Operand0);
                writer.WriteInt32(instr.Operand1);
                break;
            case Opcode.Throw: writer.Write(Opcodes.Throw); break;
            case Opcode.Yield: writer.Write(Opcodes.Yield); break;
            case Opcode.NewArray:
                writer.Write(Opcodes.NewArray);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.ArrayAppend: writer.Write(Opcodes.ArrayAppend); break;
            case Opcode.ArrayAppendSpread: writer.Write(Opcodes.ArrayAppendSpread); break;
            case Opcode.NewGenerator: writer.Write(Opcodes.NewGenerator); break;
            case Opcode.LoadElement:
                writer.Write(instr.AllowOrdinaryIndexKey ? Opcodes.LoadOrdinaryIndex : Opcodes.LoadElement);
                break;
            case Opcode.StoreElement:
                writer.Write(instr.AllowOrdinaryIndexKey ? Opcodes.StoreOrdinaryIndex : Opcodes.StoreElement);
                break;
            case Opcode.LoadFunc:
                writer.Write(Opcodes.LoadFunc);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.CallDynamic:
                writer.Write(Opcodes.CallDynamic);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.CallDynamicArray:
                writer.Write(Opcodes.CallDynamicArray);
                break;
            case Opcode.MakeClosure:
                writer.Write(Opcodes.MakeClosure);
                writer.WriteInt32(instr.Operand0);
                writer.WriteInt32(instr.Operand1);
                break;
            case Opcode.CmpEq_Any: writer.Write(Opcodes.CmpEqAny); break;
            case Opcode.CmpNe_Any: writer.Write(Opcodes.CmpNeAny); break;
            case Opcode.CmpStrictEq_Any: writer.Write(Opcodes.CmpStrictEqAny); break;
            case Opcode.CmpStrictNe_Any: writer.Write(Opcodes.CmpStrictNeAny); break;
            case Opcode.Pow_F64: writer.Write(Opcodes.PowF64); break;
            case Opcode.TypeOf: writer.Write(Opcodes.TypeOf); break;
            case Opcode.DeleteField:
                writer.Write(instr.AllowOrdinaryOwnDelete ? Opcodes.DeleteOwnField : Opcodes.DeleteField);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.DeleteIndex: writer.Write(instr.AllowOrdinaryOwnDelete ? Opcodes.DeleteOwnIndex : Opcodes.DeleteIndex); break;
            case Opcode.EnterTry:
                writer.Write(Opcodes.EnterTry);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.LeaveTry: writer.Write(Opcodes.LeaveTry); break;
            case Opcode.NewMap: writer.Write(Opcodes.NewMap); break;
            case Opcode.TypeCheck:
                writer.Write(Opcodes.TypeCheck);
                writer.WriteInt32(instr.Operand0);
                break;
            case Opcode.NullCheck: writer.Write(Opcodes.NullCheck); break;

            // ── DEFAULT: throw on unimplemented opcode ──
            default:
                throw new BytecodeCompilationException(
                    $"Opcode {instr.Opcode} is not implemented");
        }
    }

    // ────────────────────────────────────────────────────────
    //  String constant collection
    // ────────────────────────────────────────────────────────

    private static string[] CollectStringConstants(FunctionIR function)
    {
        var strings = new List<string>();
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var block in function.Blocks)
        {
            foreach (var instr in block.Instructions)
            {
                if (!instr.IsOrdinaryIn && instr.OperandObject is string s)
                {
                    // Keep ordinary Object visible in public IR. Only the
                    // compiler-authenticated literal site uses the bytecode carrier.
                    if (instr.IsOrdinaryObjectLiteral)
                    {
                        if (instr.Opcode != Opcode.NewObject || instr.Operand1 != 0 || s != "Object")
                            throw new InvalidOperationException("Invalid ordinary object literal IR");
                        s = BytecodeModule.StringObjectLiteralOperand;
                    }
                    // Preserve the public IR's named call/arity view; this
                    // compiler-proven immutable global has its own wire operand.
                    if (instr.IsDirectNativeBigInt)
                    {
                        if (instr.Opcode != Opcode.Call || s != "BigInt")
                            throw new InvalidOperationException("Invalid native BigInt IR call");
                        s = BytecodeModule.NativeBigIntCallOperand;
                    }
                    if (instr.Opcode is Opcode.LoadConst_String or Opcode.LoadTemplateObject or Opcode.LoadTemplateText or
                        Opcode.LoadConst_Regex or
                        Opcode.LoadConst_BigInt or
                        Opcode.Call or
                        Opcode.CallTemplateMethod or
                        Opcode.CheckTemplateReceiver or
                        Opcode.CallVirt or
                        Opcode.NewObject or
                        Opcode.LoadField or
                        Opcode.HasFieldLiteral or
                        ClassLineageIROpcodes.Test or
                        NullishReceiverIROpcodes.Check or
                        Opcode.StoreField or
                        Opcode.DeleteField or
                        Opcode.LoadGlobal or
                        Opcode.StoreGlobal or
                        Opcode.LoadFunc or
                        Opcode.MakeClosure)
                    {
                        if (!indexes.TryGetValue(s, out var index))
                        {
                            index = strings.Count;
                            indexes.Add(s, index);
                            strings.Add(s);
                        }

                        instr.Operand0 = index;
                    }
                }
            }
        }
        return strings.ToArray();
    }

    private static decimal[] CollectDecimalConstants(FunctionIR function)
    {
        var decimals = new List<decimal>();
        foreach (var block in function.Blocks)
        {
            foreach (var instr in block.Instructions)
            {
                if (instr.Opcode == Opcode.LoadConst_Decimal)
                {
                    instr.Operand0 = decimals.Count;
                    decimals.Add(Convert.ToDecimal(instr.OperandObject ?? 0m));
                }
            }
        }
        return decimals.ToArray();
    }

    // ────────────────────────────────────────────────────────
    //  Patch branch targets (block ID → byte offset)
    // ────────────────────────────────────────────────────────

    private static void PatchBranchTargets(byte[] bytecode, Dictionary<int, int> blockStarts,
        Dictionary<int, int> generatorEnters)
    {
        var stream = new MemoryStream(bytecode);
        var reader = new BinaryReader(stream);
        var writer = new BinaryWriter(stream);

        while (stream.Position < stream.Length)
        {
            byte op = reader.ReadByte();
            var fmt = OpcodeFormats.Get(op);

            if (op is Opcodes.GBlock or Opcodes.GEnter or Opcodes.GTransfer)
            {
                Patch(op == Opcodes.GBlock ? generatorEnters : blockStarts, allowAbsent: op != Opcodes.GTransfer);
                if (op == Opcodes.GEnter)
                    Patch(blockStarts, allowAbsent: true);
                else
                    stream.Seek(4, SeekOrigin.Current); // phase or exit count
            }
            else if (fmt.IsBranch)
            {
                int blockId = reader.ReadInt32();
                if (blockStarts.TryGetValue(blockId, out int byteOffset))
                {
                    stream.Seek(-4, SeekOrigin.Current);
                    writer.Write(byteOffset);
                }
            }
            else
            {
                stream.Seek(fmt.OperandBytes, SeekOrigin.Current);
            }
        }

        void Patch(Dictionary<int, int> offsets, bool allowAbsent)
        {
            var id = reader.ReadInt32();
            if (id == -1 && allowAbsent) return;
            if (!offsets.TryGetValue(id, out var offset))
                throw new BytecodeCompilationException($"Invalid generator target block {id}");
            stream.Seek(-4, SeekOrigin.Current);
            writer.Write(offset);
        }
    }

    // ────────────────────────────────────────────────────────
    //  Bytecode writer
    // ────────────────────────────────────────────────────────

    private sealed class BytecodeWriter
    {
        private readonly MemoryStream _stream = new();
        private readonly BinaryWriter _writer;

        public int Position => (int)_stream.Position;

        public BytecodeWriter()
        {
            _writer = new BinaryWriter(_stream);
        }

        public void Write(byte b) => _writer.Write(b);
        public void WriteInt32(int value) => _writer.Write(value);
        public void WriteInt64(long value) => _writer.Write(value);
        public void WriteUInt64(ulong value) => _writer.Write(value);
        public void WriteFloat(float value) => _writer.Write(value);
        public void WriteDouble(double value) => _writer.Write(value);
        public void WriteDecimal(decimal value) => _writer.Write(value);

        public byte[] ToArray() => _stream.ToArray();
    }
}
