using System.Text;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;

namespace TypeSharp.IR;

public sealed partial class IRGenerator
{
    private OrdinaryErrorConstruction? _activeErrorConstruction;
    private readonly Dictionary<OrdinaryErrorConstruction, FunctionIR> _errorConstructors = new();
    private readonly HashSet<OrdinaryErrorConstruction> _errorInitializers = new();
    private readonly HashSet<OrdinaryErrorConstruction> _errorAllocations = new();

    private FunctionIR? _currentFunction;
    private BasicBlock? _currentBlock;
    private int _tempCounter;
    private Dictionary<object, int> _localMap = new();

    // Slots that hold a closure box (heap cell with field "v") rather than the
    // value itself: captured variables and locals captured by inner functions.
    private Dictionary<object, int> _boxSlots = new();

    // Lambdas and nested function declarations are lifted: queued here while
    // the enclosing function generates, then emitted as siblings afterwards.
    private readonly Queue<BoundFunctionDeclaration> _liftedFunctions = new();
    private readonly Queue<BoundClassDeclaration> _liftedClasses = new();
    private readonly HashSet<string> _generatedFunctions = new();
    private readonly HashSet<string> _generatedClasses = new();

    private IReadOnlySet<ClassSymbol> _mathHookClasses = new HashSet<ClassSymbol>(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ClassSymbol, int> _declaredClassRows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ClassSymbol, FunctionIR> _declaredClassConstructors = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ClassSymbol, MathHookTargets> _mathTargets = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Instruction Op, ClassSymbol Declaration)> _mathAllocations = new();
    private readonly Dictionary<BoundNewExpression, Instruction?> _taggedAllocations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundNode, FunctionIR> _taggedTargets = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, FunctionIR> _taggedMethods = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Instruction Op, object Method)> _taggedLoads = new();
    private readonly List<(Instruction Op, BoundTaggedReference Reference)> _taggedReferences = new();
    private readonly Dictionary<TypedDotDeclaration, FunctionIR> _dotTargets = new(ReferenceEqualityComparer.Instance);
    private readonly List<(FunctionIR Owner, Instruction Op, TypedDotDeclaration Target)> _dotLoads = new();
    private readonly List<(BasicBlock Start, Instruction First, int Width, BasicBlock End, Instruction Last,
        TypedDotDeclaration Declaration, int Count)> _dotSites = new();
    private readonly List<(Instruction Op, BoundClassDeclaration Declaration)> _uint8LengthAllocations = new();
    private readonly Dictionary<BoundClassDeclaration, FunctionIR?> _uint8EmittedClasses =
        new(ReferenceEqualityComparer.Instance);

    // funcName -> captured variable names; direct calls to capturing functions
    // must build a closure carrying the current boxes.
    private readonly Dictionary<string, List<Symbol>> _capturesByFunction = new();
    private BoundFunctionDeclaration? _currentDeclaration;
    private readonly Dictionary<Symbol, BoundNode> _moduleConstantInitializers = new();
    private readonly Stack<LoopTargets> _loopTargets = new();
    // `break` applies to both loops and switches, while `continue` applies to
    // loops only.  Keep separate stacks so a switch nested in a loop preserves
    // the enclosing loop's continue target.
    private readonly Stack<int> _breakTargets = new();
    // Labels are installed by the loop/switch generator after it creates its
    // concrete blocks. A label is visible only while its statement is emitted.
    private readonly Dictionary<string, (int BreakTarget, int? ContinueTarget)> _labelTargets = new();
    private readonly List<string> _pendingLabels = new();

    private readonly record struct LoopTargets(int BreakBlockId, int ContinueBlockId);

    // RT-12c: class link name -> base link name of the classes this module declares (never the
    // GC-15 key classes: the runtime knows those are Error subclasses), and whether a general
    // `instanceof` was emitted. Either one makes the module carry a class lineage table.
    private readonly Dictionary<string, string> _classBases = new(StringComparer.Ordinal);
    // RT-87: base of every class that inherits from another and dispatches accessors by name.
    private readonly Dictionary<string, string> _accessorClassBases = new(StringComparer.Ordinal);
    // RT-87: accessor class names declared by several modules; kept out of dynamic dispatch.
    public IReadOnlySet<string> SharedAccessorClasses { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    // RT-97: the class declarations of the whole compilation; a unit compiled alone uses its own.
    internal ClassNameIndex? ClassNames { get; init; }
    private ClassNameIndex _classNames = new([]);
    // RT-97: the class table of this module (name -> kind) and the base of every uniquely named derived class.
    private readonly SortedDictionary<string, char> _classTable = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _redeclaredAsFields = new(StringComparer.Ordinal);
    private readonly SortedDictionary<string, string> _fieldBases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _methodClassBases = new(StringComparer.Ordinal);
    private readonly Dictionary<ClassSymbol, string> _laneKeys = new(ReferenceEqualityComparer.Instance);
    private bool _usesClassLineage;
    // The compilation as a whole needs lineage tables: every module that declares classes carries one.
    public bool ForceClassLineage { get; init; }

    /// <summary>
    /// RT-55 stage 3b. When true, a typed instance call or typed getter on a receiver that may hold null at run time
    /// is preceded by a <c>CheckReceiver</c> guard. Off by default for this low-level generator so that direct
    /// users keep the exact IR they always got; the compilation pipeline (<c>TypeScriptCompilation</c>, module
    /// loading) turns it on unless <c>ThrowOnNullishMemberRead(false)</c> was requested.
    /// </summary>
    public bool EmitNullishReceiverGuards { get; init; }
    private const string ErrorInitOperand = "Error::<init>";

    public ModuleIR Generate(BoundSourceFile sourceFile)
    {
        var module = new ModuleIR(sourceFile.FileName);
        _classBases.Clear();
        _accessorClassBases.Clear();
        _classTable.Clear();
        _redeclaredAsFields.Clear();
        _fieldBases.Clear();
        _methodClassBases.Clear();
        _classNames = ClassNames ?? new ClassNameIndex(sourceFile.ClassDeclarations);
        _laneKeys.Clear();
        _usesClassLineage = false;
        foreach (var laneClass in sourceFile.Members.OfType<BoundClassDeclaration>())
            if (laneClass.OrdinaryErrorConstruction is { } lanePair)
                _laneKeys[laneClass.Symbol] = lanePair.Key;
        _moduleConstantInitializers.Clear();
        _errorConstructors.Clear();
        _errorInitializers.Clear();
        _errorAllocations.Clear();
        _mathHookClasses = sourceFile.MathHookClasses;
        _mathTargets.Clear();
        _mathAllocations.Clear();
        _taggedAllocations.Clear();
        _taggedTargets.Clear();
        _taggedMethods.Clear();
        _taggedLoads.Clear();
        _taggedReferences.Clear();
        _dotTargets.Clear();
        _dotLoads.Clear();
        _dotSites.Clear();
        _uint8LengthAllocations.Clear();
        _uint8EmittedClasses.Clear();

        _declaredClassRows.Clear();
        _declaredClassConstructors.Clear();
        foreach (var declaration in sourceFile.InstanceofDeclarations)
            _declaredClassRows.Add(declaration, _declaredClassRows.Count);

        CollectCaptureInfo(sourceFile);
        CollectModuleConstants(sourceFile);

        var moduleInit = GenerateModuleInitializer(sourceFile);
        if (moduleInit != null)
        {
            module.AddFunction(moduleInit);
            DrainLiftedFunctions(module);
        }

        foreach (var member in sourceFile.Members)
        {
            if (member is BoundFunctionDeclaration func)
            {
                var funcIR = GenerateFunction(func);
                _generatedFunctions.Add(funcIR.Name);
                module.AddFunction(funcIR);
                DrainLiftedFunctions(module);
            }
            else if (member is BoundClassDeclaration cls)
            {
                if (_generatedClasses.Add(cls.Symbol.Name))
                    GenerateClass(module, cls);
                DrainLiftedFunctions(module);
            }
        }

        foreach (var member in sourceFile.Members)
        {
            if (member is BoundVariableDeclaration { Initializer: BoundLambdaExpression lambda, Symbol: { IsConst: false, IsExported: true } exported } &&
                IsModuleGlobalSymbol(exported) && !lambda.Function.Symbol.Parameters.Any(p => p.IsRest) &&
                !module.Functions.Any(f => f.Name == exported.Name))
                module.AddFunction(GenerateExportedVariableEntry(exported, lambda.Function.Symbol));
        }

        // Build proof only after all lifted/ordinary functions are emitted.
        // Duplicate callable spellings in the final module cannot regain eligibility.
        if (_mathAllocations.Count != 0)
        {
            var counts = module.Functions.GroupBy(f => f.Name, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            var concrete = new HashSet<FunctionIR>(module.Functions, ReferenceEqualityComparer.Instance);
            bool IsExact(FunctionIR? f) => f == null || concrete.Contains(f) && counts[f.Name] == 1 &&
                !f.IsAsync && !f.IsGenerator && f.Parameters.Count != 0 && f.Parameters[0].Name == "this";
            foreach (var (op, declaration) in _mathAllocations)
                if (_mathTargets.TryGetValue(declaration, out var pair) && IsExact(pair.ValueOf) && IsExact(pair.Text))
                    op.MathHooks = pair;
        }

        VerifyErrorConstructions(sourceFile, module);
        AttachTaggedProofs(module);
        AttachTypedDotTags(module);
        AttachUint8LengthProofs(module);
        AttachUint8SlotProofs(module);
        foreach (var pair in _methodClassBases)
            _accessorClassBases.TryAdd(pair.Key, pair.Value);
        if (_usesClassLineage || ForceClassLineage && _classBases.Count != 0)
            module.ClassBases = _classBases.Concat(_accessorClassBases.Where(pair => !_classBases.ContainsKey(pair.Key)))
                .Select(pair => new ClassBaseIR(pair.Key, pair.Value)).ToArray();
        else if (_accessorClassBases.Count != 0)
            module.ClassBases = _accessorClassBases.Select(pair => new ClassBaseIR(pair.Key, pair.Value)).ToArray();
        foreach (var function in module.Functions)
            function.ReadsMethodsByName = ReadsMethodsByName(function);
        // Appended last, so that no proof ordinal moves.
        if (_classTable.Count != 0 || _redeclaredAsFields.Count != 0)
            module.AddFunction(GenerateClassTable());
        if (_declaredClassRows.Count != 0)
            module.DeclaredClasses = sourceFile.InstanceofDeclarations.Select(symbol =>
                new DeclaredClassIR(symbol.Name, _declaredClassConstructors.GetValueOrDefault(symbol))).ToArray();
        return module;
    }

    // RT-97: whether a function reads by name something that can be a method of a class of the
    // compilation, or has a `?.()` or spread call on a member.
    private bool ReadsMethodsByName(FunctionIR function) =>
        function.ReadsComputedKey && _classNames.HasInstanceMethods ||
        function.Blocks.Any(block => block.Instructions.Any(instruction => instruction.Opcode switch
        {
            Opcode.LoadField => instruction.ReadsMember && instruction.OperandObject is string name &&
                _classNames.IsInstanceMethod(name),
            Opcode.HasFieldLiteral => instruction.OperandObject is string key && _classNames.IsInstanceMethod(key),
            Opcode.LoadObjectRestKey => _classNames.HasInstanceMethods,
            Opcode.Call => instruction.OperandObject is string target && MethodOperand.IsApply(target),
            _ => false
        }));

    private static bool MayHoldFunction(TsType type) => type switch
    {
        TsNullableType nullable => MayHoldFunction(nullable.ElementType),
        TsUnionType union => union.Types.Any(MayHoldFunction),
        TsInterfaceType shape => shape.Name == "Function",
        TsPrimitiveType or TsLiteralType or TsEnumType or TsArrayType or TsTupleType or TsMapType or TsSetType or
            TsPromiseType or TsClassType or TsRecordType or TsNullType or TsUndefinedType => false,
        _ => true
    };

    // A read by a key that can spell a method: a literal that names one, or any key that is not a number.
    private void NoteElementRead(BoundNode key)
    {
        if (key is BoundLiteralExpression { Value: string name } ? _classNames.IsInstanceMethod(name) : !key.Type.IsNumeric)
            _currentFunction!.ReadsComputedKey = true;
    }

    private void VerifyErrorConstructions(BoundSourceFile source, ModuleIR module)
    {
        if (source.OrdinaryErrorConstructions.Count == 0 && _errorConstructors.Count == 0 &&
            _errorAllocations.Count == 0)
            return;
        var expected = source.OrdinaryErrorConstructions.ToHashSet();
        if (expected.Count != source.OrdinaryErrorConstructions.Count ||
            !_errorInitializers.SetEquals(expected) || !_errorConstructors.Keys.ToHashSet().SetEquals(expected) ||
            !_errorAllocations.IsSubsetOf(expected))
            throw new InvalidOperationException("Unpaired ordinary Error subclass construction");

        var counts = module.Functions.GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach (var (pair, constructor) in _errorConstructors)
            if (constructor.Name != pair.ConstructorName || counts.GetValueOrDefault(pair.ConstructorName) != 1 ||
                counts.ContainsKey(pair.Owner.Symbol.Name + "::.ctor"))
                throw new InvalidOperationException("Ordinary Error subclass constructor does not have one private owner");
    }

    private void AttachTypedDotTags(ModuleIR module)
    {
        if (_dotSites.Count == 0) return;
        var counts = module.Functions.GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var admittedGetters = new HashSet<FunctionIR>(ReferenceEqualityComparer.Instance);
        bool TryTarget(TypedDotDeclaration declaration, out FunctionIR target)
        {
            if (!_dotTargets.TryGetValue(declaration, out target!)) return false;
            return counts.GetValueOrDefault(target.Name) == 1 && target.Blocks.Count != 0 &&
                target.Parameters.Count > 0 && target.Parameters[0].Name == "this" &&
                !target.Parameters[0].IsRest &&
                (!declaration.Getter || target.Parameters.Count == 1 && !target.IsAsync && !target.IsGenerator);
        }

        foreach (var (start, first, width, end, last, declaration, count) in _dotSites)
        {
            if (System.Text.Encoding.UTF8.GetByteCount(declaration.Key) > 4096 ||
                !TryTarget(declaration, out var target)) continue;
            int position = start.Instructions.IndexOf(first);
            int tail = end.Instructions.IndexOf(last);
            var invoke = new Instruction(TaggedIROpcodes.InvokeTypedDotTag, count);
            end.Instructions[tail] = invoke;
            for (int i = 0; i < width; i++) start.Instructions.RemoveAt(position);
            start.Instructions.Insert(position, new Instruction(TaggedIROpcodes.ResolveTypedDotTag)
            {
                TypedDotTag = new(invoke, target, declaration.Key, declaration.Getter)
            });
            if (declaration.Getter) admittedGetters.Add(target);
        }

        foreach (var (owner, op, declaration) in _dotLoads)
            if (admittedGetters.Contains(owner) && TryTarget(declaration, out var target))
                op.TypedDotGetterLoad = target;
    }

    private void AttachTaggedProofs(ModuleIR module)
    {
        if (_taggedReferences.Count == 0) return;
        var counts = module.Functions.GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        bool Exact(FunctionIR function) => counts.GetValueOrDefault(function.Name) == 1 &&
            function.Parameters.Count > 0 && function.Parameters[0].Name == "this";
        foreach (var (op, proof) in _taggedReferences)
        {
            if (proof.Allocation is not { } allocation || proof.Class is not { } cls ||
                _taggedAllocations.GetValueOrDefault(allocation) is not { } producer ||
                !string.Equals(producer.OperandObject as string, cls.Symbol.Name, StringComparison.Ordinal))
                continue;
            var entries = proof.Members
                .Where(m => _taggedTargets.TryGetValue(m, out var function) && Exact(function))
                .Select(m => new TaggedMemberIR(m is BoundMethodDeclaration method ? method.Symbol.Name :
                    ((BoundAccessorDeclaration)m).Symbol.Name, _taggedTargets[m], m is BoundAccessorDeclaration))
                .GroupBy(m => m.Key, StringComparer.Ordinal).Where(group => group.Count() == 1)
                .Select(group => group.Single()).OrderBy(m => m.Key, StringComparer.Ordinal).ToArray();
            if (entries.Length != 0) op.TaggedReference = new(producer, entries);
        }
        foreach (var (op, definition) in _taggedLoads)
            if (_taggedMethods.TryGetValue(definition, out var exact) && Exact(exact))
                op.TaggedCallableTarget = exact;
    }

    private readonly Dictionary<BoundMethodDeclaration, FunctionIR> _uint8SlotMethods =
        new(ReferenceEqualityComparer.Instance);

    private void AttachUint8SlotProofs(ModuleIR module)
    {
        if (_uint8LengthAllocations.Count == 0) return;
        var counts = module.Functions.GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var memo = new Dictionary<BoundClassDeclaration, Uint8SlotClassIR?>(ReferenceEqualityComparer.Instance);
        bool Resolve(BoundClassDeclaration cls, Uint8BoundSlot slot, string name, out FunctionIR? fn)
        {
            fn = null;
            if (slot.Barrier) return false;
            if (slot.Method == null) return true;
            return _uint8SlotMethods.TryGetValue(slot.Method, out fn) &&
                !fn.IsAsync && !fn.IsGenerator && fn.Parameters.Count == 1 &&
                fn.Parameters[0].Name == "this" && fn.Name == cls.Symbol.Name + "::" + name &&
                counts.GetValueOrDefault(fn.Name) == 1;
        }

        foreach (var (op, root) in _uint8LengthAllocations)
        {
            var path = new List<BoundClassDeclaration>();
            var visiting = new HashSet<BoundClassDeclaration>(ReferenceEqualityComparer.Instance);
            var current = root;
            while (current != null && !memo.ContainsKey(current) && _uint8EmittedClasses.ContainsKey(current) &&
                visiting.Add(current))
            {
                path.Add(current);
                current = current.Uint8LengthBaseDeclaration;
            }
            for (int i = path.Count - 1; i >= 0; --i)
            {
                var cls = path[i];
                var parent = cls.Uint8LengthBaseDeclaration is { } baseClass ? memo.GetValueOrDefault(baseClass) : null;
                if (cls.Uint8LengthHasBaseSyntax && parent == null)
                {
                    memo[cls] = null;
                    continue;
                }
                bool hasValueShape = Resolve(cls, cls.Uint8ValueSlot, "valueOf", out var value);
                bool hasTextShape = Resolve(cls, cls.Uint8TextSlot, "toString", out var text);
                if (!hasValueShape) value = null;
                if (!hasTextShape) text = null;
                byte fields = (byte)((cls.Uint8ValueSlot.Field ? 1 : 0) | (cls.Uint8TextSlot.Field ? 2 : 0));
                byte barriers = (byte)((hasValueShape ? 0 : 1) | (hasTextShape ? 0 : 2));
                byte unresolved = (byte)(barriers | ((parent?.Unresolved ?? 0) &
                    ((value == null ? 1 : 0) | (text == null ? 2 : 0))));
                memo[cls] = new Uint8SlotClassIR(cls.Symbol.Name, parent, fields, barriers, value, text,
                    fields != 0 || value != null || text != null || parent?.HasCandidate == true, unresolved);
            }
            if (memo.GetValueOrDefault(root) is { HasCandidate: true, Unresolved: 0 } proof && op.OperandObject is string owner &&
                owner == proof.Owner)
                op.Uint8SlotClass = proof;
        }
    }

    private void AttachUint8LengthProofs(ModuleIR module)
    {
        if (_uint8LengthAllocations.Count == 0) return;
        var callableCounts = module.Functions.GroupBy(f => f.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var memo = new Dictionary<BoundClassDeclaration, Uint8LengthClassIR>(ReferenceEqualityComparer.Instance);
        foreach (var (op, root) in _uint8LengthAllocations)
        {
            var path = new List<BoundClassDeclaration>();
            var visiting = new HashSet<BoundClassDeclaration>(ReferenceEqualityComparer.Instance);
            BoundClassDeclaration? current = root;
            while (current != null && !memo.ContainsKey(current) && _uint8EmittedClasses.ContainsKey(current) &&
                visiting.Add(current))
            {
                path.Add(current);
                current = current.Uint8LengthBaseDeclaration;
            }
            if (current != null && visiting.Contains(current)) continue;
            for (int i = path.Count - 1; i >= 0; --i)
            {
                var declaration = path[i];
                var getter = _uint8EmittedClasses[declaration];
                if (getter != null && (getter.IsAsync || getter.IsGenerator || getter.Parameters.Count != 1 ||
                    getter.Parameters[0].Name != "this" || getter.Name != declaration.Symbol.Name + "::get:length" ||
                    callableCounts.GetValueOrDefault(getter.Name) != 1))
                    getter = null;
                var parent = declaration.Uint8LengthBaseDeclaration is { } baseDeclaration
                    ? memo.GetValueOrDefault(baseDeclaration) : null;
                bool barrier = getter == null && declaration.HasUint8LengthDescriptor;
                memo[declaration] = new Uint8LengthClassIR(declaration.Symbol.Name, parent,
                    declaration.Uint8LengthHasBaseSyntax && parent == null, barrier, getter,
                    getter ?? (barrier ? null : parent?.EffectiveGetter));
            }
            if (memo.GetValueOrDefault(root) is { EffectiveGetter: not null } proof &&
                op.OperandObject is string owner && owner == proof.Owner)
                op.Uint8LengthClass = proof;
        }
    }

    // RT-29: bound kinds that never run in the module initialiser: they are emitted
    // as their own functions/tables (or, for classes, by the dedicated condition
    // below). Every other bound node is executed in source order, so a new
    // statement kind can no longer be dropped silently; the guard test requires
    // every Bound*Statement/Declaration to be listed in one of these two sets.
    internal static readonly IReadOnlySet<Type> ModuleInitializerExcludedKinds = new HashSet<Type>
    {
        typeof(BoundFunctionDeclaration), typeof(BoundInterfaceDeclaration), typeof(BoundEnumDeclaration),
        typeof(BoundImportDeclaration), typeof(BoundMethodDeclaration), typeof(BoundAccessorDeclaration),
        typeof(BoundConstructorDeclaration), typeof(BoundSourceFile), typeof(BoundClassDeclaration)
    };

    internal static readonly IReadOnlySet<Type> ModuleInitializerExecutedKinds = new HashSet<Type>
    {
        typeof(BoundExpressionStatement), typeof(BoundVariableDeclaration), typeof(BoundIfStatement),
        typeof(BoundSwitchStatement), typeof(BoundWhileStatement), typeof(BoundDoWhileStatement),
        typeof(BoundForStatement), typeof(BoundLabelledStatement), typeof(BoundBlockStatement),
        typeof(BoundTryStatement), typeof(BoundThrowStatement),
        // Rejected by the binder at module level; listed so that an escape is still executed, not dropped.
        typeof(BoundReturnStatement), typeof(BoundYieldStatement), typeof(BoundBreakStatement),
        typeof(BoundContinueStatement)
    };

    private static bool IsModuleInitializerStatement(BoundNode member) =>
        !ModuleInitializerExcludedKinds.Contains(member.GetType());

    private FunctionIR? GenerateModuleInitializer(BoundSourceFile sourceFile)
    {
        var executableMembers = sourceFile.Members
            .Where(member => member is not BoundClassDeclaration && IsModuleInitializerStatement(member) ||
                             member is BoundClassDeclaration cls &&
                             (cls.Decorators.Count > 0 || cls.Members.Any(m =>
                                 m is BoundStaticBlock ||
                                 m is BoundMethodDeclaration { Decorators.Count: > 0 } ||
                                 m is BoundAccessorDeclaration { Decorators.Count: > 0 } ||
                                 m is BoundFieldInitializer { Decorators.Count: > 0 } ||
                                 m is BoundFieldInitializer { Field.IsStatic: true, Initializer: not null })))
            .ToList();
        if (executableMembers.Count == 0)
            return null;

        var previousFunction = _currentFunction;
        var previousDeclaration = _currentDeclaration;
        var previousBlock = _currentBlock;
        var previousLocalMap = _localMap;
        var previousBoxSlots = _boxSlots;
        var previousTempCounter = _tempCounter;

        var function = new FunctionIR(GetModuleInitializerName(sourceFile.FileName), TsType.Void, new List<ParameterInfo>())
        {
            LocalCount = 0
        };

        _currentFunction = function;
        _currentDeclaration = null;
        _tempCounter = 0;
        _localMap = new Dictionary<object, int>();
        _boxSlots = new Dictionary<object, int>();
        _currentBlock = function.CreateBlock();

        // RT-58: module-level `let f = <arrow>` reachable before its initialiser (a function declaration
        // or an earlier statement reads it): store the sentinel once per load, so LoadGlobal does not see null.
        foreach (var member in executableMembers)
        {
            if (member is BoundVariableDeclaration { Initializer: BoundLambdaExpression, Symbol: { IsConst: false, NeedsTdzInit: true } tdzSymbol } &&
                IsModuleGlobalSymbol(tdzSymbol))
            {
                EmitTdzSentinel(tdzSymbol);
                _currentBlock.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0, GetModuleGlobalKey(tdzSymbol)));
            }
        }

        foreach (var member in executableMembers)
            GenerateStatement(member);

        function.LocalCount = _tempCounter;
        if (!_currentBlock.EndsInBranch)
            EmitReturnVoid();

        _currentFunction = previousFunction;
        _currentDeclaration = previousDeclaration;
        _currentBlock = previousBlock;
        _localMap = previousLocalMap;
        _boxSlots = previousBoxSlots;
        _tempCounter = previousTempCounter;

        return function;
    }

    // `export let h = () => ...` stays a variable (it can be reassigned), but the
    // host invokes exports by function name: this entry calls the CURRENT value.
    private FunctionIR GenerateExportedVariableEntry(LocalSymbol variable, FunctionSymbol signature)
    {
        var parameters = signature.Parameters.Select(p => new ParameterInfo(p.Name, p.Type)).ToList();
        var function = new FunctionIR(variable.Name, signature.Type, parameters)
        {
            IsAsync = false,
            LocalCount = parameters.Count
        };
        var previousFunction = _currentFunction;
        var previousBlock = _currentBlock;
        _currentFunction = function;
        _currentBlock = function.CreateBlock();
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadGlobal, 0, 0, GetModuleGlobalKey(variable)));
        for (int i = 0; i < parameters.Count; i++)
            EmitLoadArg(i);
        _currentBlock.Instructions.Add(new Instruction(Opcode.CallDynamic, parameters.Count));
        EmitReturn();
        _currentFunction = previousFunction;
        _currentBlock = previousBlock;
        return function;
    }

    private void CollectModuleConstants(BoundSourceFile sourceFile)
    {
        foreach (var declaration in sourceFile.Members.OfType<BoundVariableDeclaration>())
        {
            if (declaration.Symbol.IsConst
                && declaration.Initializer != null
                && IsCompileTimeConstant(declaration.Initializer))
            {
                _moduleConstantInitializers[declaration.Symbol] = declaration.Initializer;
            }
        }
    }

    private static bool IsCompileTimeConstant(BoundNode node)
    {
        return node switch
        {
            BoundLiteralExpression => true,
            BoundUnaryExpression unary => IsCompileTimeConstant(unary.Operand),
            BoundBinaryExpression binary => IsCompileTimeConstant(binary.Left) && IsCompileTimeConstant(binary.Right),
            BoundConditionalExpression conditional =>
                IsCompileTimeConstant(conditional.Condition)
                && IsCompileTimeConstant(conditional.WhenTrue)
                && IsCompileTimeConstant(conditional.WhenFalse),
            _ => false
        };
    }

    private void CollectCaptureInfo(BoundNode node)
    {
        switch (node)
        {
            case BoundSourceFile file:
                foreach (var member in file.Members) CollectCaptureInfo(member);
                break;
            case BoundFunctionDeclaration func:
                if (func.CapturedVariables.Count > 0)
                    _capturesByFunction[func.Symbol.EmitName] = func.CapturedVariables.ToList();
                foreach (var parameter in func.Symbol.Parameters)
                    if (parameter.DefaultExpression != null)
                        CollectCaptureInfo(parameter.DefaultExpression);
                CollectCaptureInfo(func.Body);
                break;
            case BoundClassDeclaration cls:
                foreach (var decorator in cls.Decorators) CollectCaptureInfo(decorator);
                foreach (var member in cls.Members) CollectCaptureInfo(member);
                break;
            case BoundMethodDeclaration method:
                foreach (var decorator in method.Decorators) CollectCaptureInfo(decorator);
                foreach (var parameter in method.Symbol.Parameters)
                    if (parameter.DefaultExpression != null)
                        CollectCaptureInfo(parameter.DefaultExpression);
                CollectCaptureInfo(method.Body);
                break;
            case BoundAccessorDeclaration accessor:
                foreach (var decorator in accessor.Decorators) CollectCaptureInfo(decorator);
                if (accessor.Parameter?.DefaultExpression is { } accessorDefault)
                    CollectCaptureInfo(accessorDefault);
                CollectCaptureInfo(accessor.Body);
                break;
            case BoundFieldInitializer field:
                foreach (var decorator in field.Decorators) CollectCaptureInfo(decorator);
                if (field.Initializer != null) CollectCaptureInfo(field.Initializer);
                break;
            case BoundStaticBlock staticBlock:
                CollectCaptureInfo(staticBlock.Body);
                break;
            case BoundConstructorDeclaration ctor:
                foreach (var parameter in ctor.Symbol.Parameters)
                    if (parameter.DefaultExpression != null)
                        CollectCaptureInfo(parameter.DefaultExpression);
                CollectCaptureInfo(ctor.Body);
                break;
            case BoundBlockStatement block:
                foreach (var stmt in block.Statements) CollectCaptureInfo(stmt);
                break;
            case BoundVariableDeclaration { Initializer: not null } varDecl:
                CollectCaptureInfo(varDecl.Initializer);
                break;
            case BoundExpressionStatement stmt:
                CollectCaptureInfo(stmt.Expression);
                break;
            case BoundReturnStatement { Value: not null } ret:
                CollectCaptureInfo(ret.Value);
                break;
            case BoundIfStatement ifStmt:
                CollectCaptureInfo(ifStmt.Condition);
                CollectCaptureInfo(ifStmt.ThenBranch);
                if (ifStmt.ElseBranch != null) CollectCaptureInfo(ifStmt.ElseBranch);
                break;
            case BoundSwitchStatement switchStmt:
                CollectCaptureInfo(switchStmt.Expression);
                foreach (var clause in switchStmt.Clauses)
                {
                    if (clause.Test != null) CollectCaptureInfo(clause.Test);
                    foreach (var statement in clause.Statements) CollectCaptureInfo(statement);
                }
                break;
            case BoundWhileStatement whileStmt:
                CollectCaptureInfo(whileStmt.Condition);
                CollectCaptureInfo(whileStmt.Body);
                break;
            case BoundDoWhileStatement doWhileStmt:
                CollectCaptureInfo(doWhileStmt.Body);
                CollectCaptureInfo(doWhileStmt.Condition);
                break;
            case BoundForStatement forStmt:
                if (forStmt.Initializer != null) CollectCaptureInfo(forStmt.Initializer);
                if (forStmt.Condition != null) CollectCaptureInfo(forStmt.Condition);
                if (forStmt.Iterator != null) CollectCaptureInfo(forStmt.Iterator);
                CollectCaptureInfo(forStmt.Body);
                break;
            case BoundBreakStatement:
            case BoundContinueStatement:
                break;
            case BoundTryStatement tryStmt:
                CollectCaptureInfo(tryStmt.TryBlock);
                if (tryStmt.CatchBlock != null) CollectCaptureInfo(tryStmt.CatchBlock);
                if (tryStmt.FinallyBlock != null) CollectCaptureInfo(tryStmt.FinallyBlock);
                break;
            case BoundThrowStatement throwStmt:
                CollectCaptureInfo(throwStmt.Expression);
                break;
            case BoundLambdaExpression lambda:
                CollectCaptureInfo(lambda.Function);
                break;
            case BoundBinaryExpression bin:
                CollectCaptureInfo(bin.Left);
                CollectCaptureInfo(bin.Right);
                break;
            case BoundUnaryExpression unary:
                CollectCaptureInfo(unary.Operand);
                break;
            case BoundCallExpression call:
                CollectCaptureInfo(call.Callee);
                foreach (var arg in call.Arguments) CollectCaptureInfo(arg);
                break;
            case BoundAssignmentExpression assign:
                CollectCaptureInfo(assign.Target);
                CollectCaptureInfo(assign.Value);
                break;
            case BoundSequenceExpression sequence:
                foreach (var part in sequence.Expressions) CollectCaptureInfo(part);
                break;
            case BoundConditionalExpression cond:
                CollectCaptureInfo(cond.Condition);
                CollectCaptureInfo(cond.WhenTrue);
                CollectCaptureInfo(cond.WhenFalse);
                break;
            case BoundMemberAccessExpression member:
                CollectCaptureInfo(member.Object);
                break;
            case BoundIndexExpression index:
                CollectCaptureInfo(index.Object);
                CollectCaptureInfo(index.Index);
                break;
            case BoundNormalizeObjectRestKeyExpression normalize:
                CollectCaptureInfo(normalize.Source);
                CollectCaptureInfo(normalize.RawKey);
                break;
            case BoundLoadObjectRestKeyExpression scopedRead:
                CollectCaptureInfo(scopedRead.Source);
                CollectCaptureInfo(scopedRead.RawKey);
                CollectCaptureInfo(scopedRead.NormalizedKey);
                break;
            case BoundObjectRestExpression { ScopedExcludedKeys: { } scoped } rest:
                CollectCaptureInfo(rest.Source);
                foreach (var key in scoped) CollectCaptureInfo(key);
                break;
            case BoundDestructuringAssignmentExpression assignment when CanEmitScopedDestructuring(assignment):
                foreach (var temp in assignment.Temporaries) CollectCaptureInfo(temp);
                foreach (var step in assignment.ScopedSteps!) CollectCaptureInfo(step);
                CollectCaptureInfo(assignment.Result);
                break;
            case BoundArrayLiteralExpression arr:
                foreach (var element in arr.Elements) CollectCaptureInfo(element);
                break;
            case BoundArrayConstructionExpression arrCtor:
                foreach (var arg in arrCtor.Arguments) CollectCaptureInfo(arg);
                break;
            case BoundObjectLiteralExpression obj:
                foreach (var prop in obj.Properties) CollectCaptureInfo(prop.Value);
                break;
            case BoundCastExpression cast:
                CollectCaptureInfo(cast.Operand);
                break;
            case BoundTypeofExpression typeofExpr:
                CollectCaptureInfo(typeofExpr.Operand);
                break;
            case BoundVoidExpression voidExpr:
                CollectCaptureInfo(voidExpr.Operand);
                break;
            case BoundDeleteFieldExpression deleteField:
                CollectCaptureInfo(deleteField.Object);
                break;
            case BoundDeleteIndexExpression deleteIndex:
                CollectCaptureInfo(deleteIndex.Object);
                CollectCaptureInfo(deleteIndex.Index);
                break;
            case BoundDeleteNonReferenceExpression deleteNonRef:
                CollectCaptureInfo(deleteNonRef.Operand);
                break;
            case BoundNewExpression newExpr:
                foreach (var arg in newExpr.Arguments) CollectCaptureInfo(arg);
                break;
            case BoundAwaitExpression awaitExpr:
                CollectCaptureInfo(awaitExpr.Expression);
                break;
        }
    }

    private void DrainLiftedFunctions(ModuleIR module)
    {
        while (_liftedFunctions.Count > 0 || _liftedClasses.Count > 0)
        {
            while (_liftedFunctions.Count > 0)
            {
                var pending = _liftedFunctions.Dequeue();
                if (!_generatedFunctions.Add(pending.Symbol.EmitName))
                    continue;
                module.AddFunction(GenerateFunction(pending));
            }

            while (_liftedClasses.Count > 0)
            {
                var pendingClass = _liftedClasses.Dequeue();
                if (!_generatedClasses.Add(pendingClass.Symbol.Name))
                    continue;
                GenerateClass(module, pendingClass);
            }
        }
    }

    private static bool ContainsCapturedThis(BoundNode node)
    {
        switch (node)
        {
            case BoundFunctionDeclaration func:
                if (func.CapturedVariables.Any(symbol => symbol.Name == "this"))
                    return true;
                return ContainsCapturedThis(func.Body);
            case BoundLambdaExpression lambda:
                return ContainsCapturedThis(lambda.Function);
            case BoundBlockStatement block:
                return block.Statements.Any(ContainsCapturedThis);
            case BoundVariableDeclaration { Initializer: not null } varDecl:
                return ContainsCapturedThis(varDecl.Initializer);
            case BoundExpressionStatement stmt:
                return ContainsCapturedThis(stmt.Expression);
            case BoundReturnStatement { Value: not null } ret:
                return ContainsCapturedThis(ret.Value);
            case BoundSwitchStatement switchStmt:
                return ContainsCapturedThis(switchStmt.Expression)
                    || switchStmt.Clauses.Any(clause =>
                        (clause.Test != null && ContainsCapturedThis(clause.Test))
                        || clause.Statements.Any(ContainsCapturedThis));
            case BoundIfStatement ifStmt:
                return ContainsCapturedThis(ifStmt.Condition)
                    || ContainsCapturedThis(ifStmt.ThenBranch)
                    || (ifStmt.ElseBranch != null && ContainsCapturedThis(ifStmt.ElseBranch));
            case BoundWhileStatement whileStmt:
                return ContainsCapturedThis(whileStmt.Condition) || ContainsCapturedThis(whileStmt.Body);
            case BoundDoWhileStatement doWhileStmt:
                return ContainsCapturedThis(doWhileStmt.Body) || ContainsCapturedThis(doWhileStmt.Condition);
            case BoundForStatement forStmt:
                return (forStmt.Initializer != null && ContainsCapturedThis(forStmt.Initializer))
                    || (forStmt.Condition != null && ContainsCapturedThis(forStmt.Condition))
                    || (forStmt.Iterator != null && ContainsCapturedThis(forStmt.Iterator))
                    || ContainsCapturedThis(forStmt.Body);
            case BoundTryStatement tryStmt:
                return ContainsCapturedThis(tryStmt.TryBlock)
                    || (tryStmt.CatchBlock != null && ContainsCapturedThis(tryStmt.CatchBlock))
                    || (tryStmt.FinallyBlock != null && ContainsCapturedThis(tryStmt.FinallyBlock));
            case BoundThrowStatement throwStmt:
                return ContainsCapturedThis(throwStmt.Expression);
            case BoundBinaryExpression bin:
                return ContainsCapturedThis(bin.Left) || ContainsCapturedThis(bin.Right);
            case BoundUnaryExpression unary:
                return ContainsCapturedThis(unary.Operand);
            case BoundCallExpression call:
                return ContainsCapturedThis(call.Callee) || call.Arguments.Any(ContainsCapturedThis);
            case BoundAssignmentExpression assign:
                return ContainsCapturedThis(assign.Target) || ContainsCapturedThis(assign.Value);
            case BoundSequenceExpression sequence:
                return sequence.Expressions.Any(ContainsCapturedThis);
            case BoundConditionalExpression cond:
                return ContainsCapturedThis(cond.Condition)
                    || ContainsCapturedThis(cond.WhenTrue)
                    || ContainsCapturedThis(cond.WhenFalse);
            case BoundMemberAccessExpression member:
                return ContainsCapturedThis(member.Object);
            case BoundIndexExpression index:
                return ContainsCapturedThis(index.Object) || ContainsCapturedThis(index.Index);
            case BoundNormalizeObjectRestKeyExpression normalize:
                return ContainsCapturedThis(normalize.Source) || ContainsCapturedThis(normalize.RawKey);
            case BoundLoadObjectRestKeyExpression scopedRead:
                return ContainsCapturedThis(scopedRead.Source) || ContainsCapturedThis(scopedRead.RawKey)
                    || ContainsCapturedThis(scopedRead.NormalizedKey);
            case BoundObjectRestExpression { ScopedExcludedKeys: { } scoped } rest:
                return ContainsCapturedThis(rest.Source) || scoped.Any(ContainsCapturedThis);
            case BoundDestructuringAssignmentExpression assignment when CanEmitScopedDestructuring(assignment):
                return assignment.Temporaries.Any(ContainsCapturedThis) || assignment.ScopedSteps!.Any(ContainsCapturedThis)
                    || ContainsCapturedThis(assignment.Result);
            case BoundArrayLiteralExpression arr:
                return arr.Elements.Any(ContainsCapturedThis);
            case BoundArrayConstructionExpression arrCtor:
                return arrCtor.Arguments.Any(ContainsCapturedThis);
            case BoundObjectLiteralExpression obj:
                return obj.Properties.Any(property => ContainsCapturedThis(property.Value));
            case BoundCastExpression cast:
                return ContainsCapturedThis(cast.Operand);
            case BoundTypeofExpression typeofExpr:
                return ContainsCapturedThis(typeofExpr.Operand);
            case BoundVoidExpression voidExpr:
                return ContainsCapturedThis(voidExpr.Operand);
            case BoundNewExpression newExpr:
                return newExpr.Arguments.Any(ContainsCapturedThis);
            case BoundAwaitExpression awaitExpr:
                return ContainsCapturedThis(awaitExpr.Expression);
            default:
                return false;
        }
    }

    private FunctionIR GenerateFunction(BoundFunctionDeclaration func)
    {
        var parameters = func.Symbol.Parameters
            .Select(p => new ParameterInfo(p.Name, p.Type, p.IsRest))
            .ToList();

        var funcIR = new FunctionIR(func.Symbol.EmitName, func.Symbol.Type, parameters)
        {
            IsAsync = func.Symbol.IsAsync,
            IsGenerator = func.Symbol.IsGenerator,
            UsesGeneratorRegions = func.Symbol.IsGenerator && !func.Symbol.IsAsync && RequiresGeneratorRegions(func.Body),
            LocalCount = 0
        };
        funcIR.CapturedVariables.AddRange(func.CapturedVariables.Select(s => s.Name));

        _currentFunction = funcIR;
        _currentDeclaration = func;
        _tempCounter = 0;
        _localMap = new Dictionary<object, int>();
        _boxSlots = new Dictionary<object, int>();

        var entryBlock = funcIR.CreateBlock();
        _currentBlock = entryBlock;

        foreach (var param in func.Symbol.Parameters)
        {
            int idx = func.Symbol.Parameters.IndexOf(param);
            _localMap[SlotKey(param)] = idx;
        }
        _tempCounter = func.Symbol.Parameters.Count;

        // Slots for captured boxes follow the parameters; the VM installs them
        // from the closure environment on invocation.
        foreach (var captured in func.CapturedVariables)
        {
            int slot = _tempCounter++;
            _localMap[SlotKey(captured)] = slot;
            _boxSlots[SlotKey(captured)] = slot;
        }

        EmitOwnedReceiverBox(func.Receiver);
        GenerateDefaultParameterInitializers(func.Symbol.Parameters, argumentOffset: 0);

        // Parameters that inner functions capture are re-homed into boxes.
        foreach (var param in func.Symbol.Parameters)
        {
            if (!param.IsCaptured)
                continue;
            int paramIdx = func.Symbol.Parameters.IndexOf(param);
            int boxSlot = _tempCounter++;
            _currentBlock.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
            EmitLoadArg(paramIdx);
            _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
            EmitStoreLocal(boxSlot);
            _localMap[SlotKey(param)] = boxSlot;
            _boxSlots[SlotKey(param)] = boxSlot;
        }

        GenerateStatement(func.Body);

        funcIR.LocalCount = _tempCounter;

        if (!_currentBlock.EndsInBranch)
        {
            EmitReturnVoid();
        }

        if (funcIR.UsesGeneratorRegions)
            FinishGeneratorRegions(funcIR);
        return funcIR;
    }

    private static bool IsBoxedSymbol(Symbol symbol) => symbol switch
    {
        LocalSymbol { IsCaptured: true } => true,
        ParameterSymbol { IsCaptured: true } => true,
        _ => false
    };

    // Local and box storage is keyed by symbol identity so shadowed names
    // (`{ let x } x`, nested `for (let i)`) get distinct slots. The implicit
    // receiver keeps the legacy "this" key: closures resolve it by name.
    private static object SlotKey(Symbol symbol) => symbol.Name == "this" ? "this" : symbol;

    private int GetBoxSlot(Symbol symbol)
    {
        if (_boxSlots.TryGetValue(SlotKey(symbol), out int slot))
            return slot;
        throw new InvalidOperationException(
            $"Captured variable '{symbol.Name}' has no box in function '{_currentFunction?.Name}'");
    }

    private void EmitClosureCreation(string functionName, IReadOnlyList<Symbol> captured)
    {
        foreach (var symbol in captured)
            EmitLoadLocal(GetBoxSlot(symbol));
        _currentBlock!.Instructions.Add(new Instruction(Opcode.MakeClosure, 0, captured.Count, functionName));
    }

    private FunctionIR GenerateMethodFunction(string className, string methodName, TsType returnType,
        List<ParameterSymbol> explicitParams, BoundNode body, BoundReceiver? receiver, bool isAsync = false)
    {
        var parameters = new List<ParameterInfo>();
        parameters.Add(new ParameterInfo("this", new TsClassType(className)));
        foreach (var p in explicitParams)
            parameters.Add(new ParameterInfo(p.Name, p.Type, p.IsRest));

        var qualifiedName = $"{className}::{methodName}";
        var funcIR = new FunctionIR(qualifiedName, returnType, parameters)
        {
            IsAsync = isAsync,
            IsGenerator = false,
            LocalCount = 0
        };

        _currentFunction = funcIR;
        _tempCounter = 0;
        _localMap = new Dictionary<object, int>();
        _boxSlots = new Dictionary<object, int>();

        var entryBlock = funcIR.CreateBlock();
        _currentBlock = entryBlock;

        _localMap["this"] = 0;
        for (int i = 0; i < explicitParams.Count; i++)
            _localMap[SlotKey(explicitParams[i])] = i + 1;
        _tempCounter = 1 + explicitParams.Count;

        // Only legacy manually-built bound trees lack the explicit owner.
        // Their original slot-0 capture convention remains supported.
        if (receiver == null && ContainsCapturedThis(body))
        {
            int boxSlot = _tempCounter++;
            _currentBlock.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
            EmitLoadArg(0);
            _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
            EmitStoreLocal(boxSlot);
            _localMap["this"] = boxSlot;
            _boxSlots["this"] = boxSlot;
        }

        EmitOwnedReceiverBox(receiver);
        GenerateDefaultParameterInitializers(explicitParams, argumentOffset: 1);

        foreach (var param in explicitParams)
        {
            if (!param.IsCaptured)
                continue;
            int paramIdx = explicitParams.IndexOf(param) + 1;
            int boxSlot = _tempCounter++;
            _currentBlock.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
            EmitLoadArg(paramIdx);
            _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
            EmitStoreLocal(boxSlot);
            _localMap[SlotKey(param)] = boxSlot;
            _boxSlots[SlotKey(param)] = boxSlot;
        }

        GenerateStatement(body);

        funcIR.LocalCount = _tempCounter;

        if (!_currentBlock.EndsInBranch)
        {
            EmitReturnVoid();
        }

        return funcIR;
    }

    private void GenerateClass(ModuleIR module, BoundClassDeclaration cls)
    {
        // Anonymous class expressions ($class_expr_N) are numbered per module, so their names are not
        // a runtime identity: they stay out of the table (and cannot be instanceof targets).
        if (cls.OrdinaryErrorConstruction == null &&
            !cls.Symbol.ClassType.Name.StartsWith("$class_expr_", StringComparison.Ordinal))
            _classBases.TryAdd(cls.Symbol.ClassType.Name, cls.LineageBase);
        if (cls.OrdinaryErrorConstruction == null && cls.LineageBase.Length != 0 &&
            !SharedAccessorClasses.Contains(cls.Symbol.ClassType.Name) &&
            Binder.HasDispatchedAccessors(cls.Symbol.ClassType, SharedAccessorClasses))
            _accessorClassBases.TryAdd(cls.Symbol.ClassType.Name, cls.LineageBase);
        if (cls.OrdinaryErrorConstruction == null && cls.Symbol.Name == cls.Symbol.ClassType.Name)
        {
            var kind = ClassTableKind(cls);
            _classTable[cls.Symbol.Name] = kind;
            if (kind == MethodOperand.DerivedClass)
                _methodClassBases.TryAdd(cls.Symbol.Name, cls.LineageBase);
            else if (kind == MethodOperand.UnknownBaseClass && cls.Symbol.ClassType.BaseType is { } scriptBase &&
                scriptBase.Name != cls.Symbol.Name && IsNamedBase(scriptBase))
                _fieldBases[cls.Symbol.Name] = scriptBase.Name;
        }
        _redeclaredAsFields.UnionWith(cls.RedeclaredMethods);
        FunctionIR? mathValueOf = null, mathToString = null, uint8LengthGetter = null;
        foreach (var member in cls.Members)
        {
            switch (member)
            {
                case BoundConstructorDeclaration ctor:
                {
                    var pair = ctor.OrdinaryErrorConstruction;
                    if (pair != cls.OrdinaryErrorConstruction || pair != null &&
                        (!ReferenceEquals(pair.Owner, cls) || !ReferenceEquals(pair.Constructor, ctor) ||
                         _declaredClassRows.ContainsKey(cls.Symbol)))
                        throw new InvalidOperationException("Invalid ordinary Error subclass constructor owner");
                    FunctionIR funcIR;
                    var previous = _activeErrorConstruction;
                    _activeErrorConstruction = pair;
                    try
                    {
                        funcIR = GenerateMethodFunction(
                            pair?.Key ?? cls.Symbol.Name, ".ctor", TsType.Void,
                            ctor.Symbol.Parameters, ctor.Body, ctor.Receiver, ctor.Symbol.IsAsync);
                    }
                    finally
                    {
                        _activeErrorConstruction = previous;
                    }
                    if (pair != null)
                        _errorConstructors.Add(pair, funcIR);
                    module.AddFunction(funcIR);
                    if (_declaredClassRows.ContainsKey(cls.Symbol))
                        _declaredClassConstructors.Add(cls.Symbol, funcIR);
                    break;
                }
                case BoundMethodDeclaration method:
                {
                    var funcIR = GenerateMethodFunction(
                        cls.Symbol.Name, method.Symbol.RuntimeName ?? method.Symbol.Name, method.Symbol.Type,
                        method.Symbol.Parameters, method.Body, method.Receiver, method.Symbol.IsAsync);
                    funcIR.IsStaticMethod = method.Symbol.IsStatic;
                    funcIR.IsSharedNameMethod = _classNames.IsRepeatedWithExtends(cls.Symbol.ClassType.Name);
                    funcIR.IsInstanceMethod = !method.Symbol.IsStatic && !method.Symbol.IsPrivateName &&
                        method.Symbol.HasManagedBody && cls.OrdinaryErrorConstruction == null;
                    module.AddFunction(funcIR);
                    if (!method.Symbol.IsStatic && !method.Symbol.IsPrivateName && method.Symbol.HasManagedBody &&
                        cls.Symbol.ClassType.Methods.TryGetValue(method.Symbol.Name, out var definition) &&
                        definition.ManagedDeclaration is { } identity &&
                        (definition.RuntimeName ?? definition.Name) == (method.Symbol.RuntimeName ?? method.Symbol.Name))
                    {
                        _taggedTargets[method] = funcIR;
                        _taggedMethods[identity] = funcIR;
                    }
                    if (method.TypedDotDeclaration is { } dot && ReferenceEquals(dot.Owner, cls.Symbol.ClassType))
                        _dotTargets.Add(dot, funcIR);
                    if (ReferenceEquals(method, cls.Uint8ValueSlot.Method) || ReferenceEquals(method, cls.Uint8TextSlot.Method))
                        _uint8SlotMethods.Add(method, funcIR);
                    if (_mathHookClasses.Contains(cls.Symbol) && method.IsDeclaredMathHook)
                    {
                        if (method.Symbol.Name == "valueOf") mathValueOf = funcIR;
                        else mathToString = funcIR;
                    }
                    break;
                }
                case BoundAccessorDeclaration accessor:
                {
                    var funcIR = GenerateAccessorFunction(accessor);
                    if (!accessor.Symbol.IsStatic && !accessor.Symbol.IsPrivateName && cls.OrdinaryErrorConstruction == null)
                        funcIR.AccessorMark = SharedAccessorClasses.Contains(cls.Symbol.ClassType.Name)
                            ? AccessorOperand.SharedPrefix + cls.Symbol.ClassType.Name
                            : AccessorOperand.Dispatched;
                    module.AddFunction(funcIR);
                    if (accessor.IsGetter && !accessor.Symbol.IsStatic && !accessor.Symbol.IsPrivateName)
                        _taggedTargets[accessor] = funcIR;
                    if (accessor.TypedDotDeclaration is { } dot && ReferenceEquals(dot.Owner, cls.Symbol.ClassType))
                        _dotTargets.Add(dot, funcIR);
                    if (ReferenceEquals(accessor, cls.Uint8LengthOwnGetter)) uint8LengthGetter = funcIR;
                    break;
                }
                case BoundStaticBlock staticBlock:
                {
                    var funcIR = GenerateStaticBlockFunction(staticBlock);
                    module.AddFunction(funcIR);
                    break;
                }
                case BoundFieldInitializer:
                    break;
            }
        }
        if (cls.IsUint8LengthOrdinaryClass) _uint8EmittedClasses.Add(cls, uint8LengthGetter);
        if (mathValueOf != null || mathToString != null)
            _mathTargets.Add(cls.Symbol, new MathHookTargets(cls.Symbol.Name, mathValueOf, mathToString));
    }

    // RT-97: what the runtime may conclude about the ancestors of a class from its name.
    private char ClassTableKind(BoundClassDeclaration cls)
    {
        var name = cls.Symbol.Name;
        if (_classNames.IsRepeated(name))
            return MethodOperand.SharedClass;
        if (!cls.Uint8LengthHasBaseSyntax)
            return MethodOperand.RootClass;
        // Anonymous class expressions get no row: their numbered names are not a runtime identity.
        var parent = cls.Symbol.ClassType.BaseType;
        bool named = parent != null && cls.LineageBase == parent.Name && parent.Name != name &&
            !name.StartsWith("$class_expr_", StringComparison.Ordinal) &&
            IsNamedBase(parent) &&
            Encoding.UTF8.GetByteCount(name) <= MaxLineageNameBytes &&
            Encoding.UTF8.GetByteCount(parent.Name) <= MaxLineageNameBytes;
        if (!named)
            return MethodOperand.UnknownBaseClass;
        return Binder.IsBuiltinErrorName(parent!.Name) && _classNames.Declares(parent) && !Binder.ReachesBuiltinError(parent)
            ? MethodOperand.ErrorNamedBaseClass(parent.Name) : MethodOperand.DerivedClass;
    }

    // A class of the compilation, or a builtin Error no class of it takes the name of.
    private bool IsNamedBase(TsClassType parent) =>
        _classNames.Declares(parent) || Binder.IsBuiltinErrorName(parent.Name) && !_classNames.IsDeclared(parent.Name);

    // ClassLineage.MaxNameBytes: a longer name cannot have a row.
    private const int MaxLineageNameBytes = 1024;

    // A function nothing calls, whose constants list the classes of the module.
    private FunctionIR GenerateClassTable()
    {
        var table = new FunctionIR(MethodOperand.ClassTable, TsType.Void, [])
        {
            ClassTable = _classTable.Select(entry => entry.Value + entry.Key)
                .Concat(_redeclaredAsFields.Select(method => MethodOperand.FieldOverMethod + method))
                .Concat(_fieldBases.Select(entry =>
                    $"{MethodOperand.FieldBase}{entry.Key}{MethodOperand.FieldBaseSeparator}{entry.Value}")).ToArray()
        };
        table.CreateBlock().Instructions.Add(new Instruction(Opcode.ReturnVoid));
        return table;
    }

    private FunctionIR GenerateAccessorFunction(BoundAccessorDeclaration accessor)
    {
        var parameters = new List<ParameterInfo>
        {
            new("this", new TsClassType(accessor.ClassName))
        };
        if (!accessor.IsGetter && accessor.Parameter != null)
            parameters.Add(new ParameterInfo(accessor.Parameter.Name, accessor.Parameter.Type, accessor.Parameter.IsRest));

        var functionName = accessor.IsGetter
            ? accessor.Symbol.GetterName ?? $"{accessor.ClassName}::get:{accessor.Symbol.Name}"
            : accessor.Symbol.SetterName ?? $"{accessor.ClassName}::set:{accessor.Symbol.Name}";
        var funcIR = new FunctionIR(functionName, accessor.IsGetter ? accessor.Symbol.Type : TsType.Void, parameters)
        {
            LocalCount = 0
        };

        var previousFunction = _currentFunction;
        var previousBlock = _currentBlock;
        var previousLocalMap = _localMap;
        var previousBoxSlots = _boxSlots;
        var previousTempCounter = _tempCounter;

        _currentFunction = funcIR;
        _tempCounter = 0;
        _localMap = new Dictionary<object, int> { ["this"] = 0 };
        if (!accessor.IsGetter && accessor.Parameter != null)
            _localMap[SlotKey(accessor.Parameter)] = 1;
        _boxSlots = new Dictionary<object, int>();
        _tempCounter = parameters.Count;
        _currentBlock = funcIR.CreateBlock();

        EmitOwnedReceiverBox(accessor.Receiver);
        if (accessor.Parameter != null)
            GenerateDefaultParameterInitializers([accessor.Parameter], argumentOffset: 1);
        GenerateStatement(accessor.Body);
        funcIR.LocalCount = _tempCounter;
        if (!_currentBlock.EndsInBranch)
            EmitReturnVoid();

        _currentFunction = previousFunction;
        _currentBlock = previousBlock;
        _localMap = previousLocalMap;
        _boxSlots = previousBoxSlots;
        _tempCounter = previousTempCounter;

        return funcIR;
    }

    private FunctionIR GenerateStaticBlockFunction(BoundStaticBlock staticBlock)
    {
        var functionName = $"{staticBlock.ClassName}::static:{staticBlock.Ordinal}";
        var funcIR = new FunctionIR(functionName, TsType.Void, new List<ParameterInfo>())
        {
            LocalCount = 0
        };

        var previousFunction = _currentFunction;
        var previousBlock = _currentBlock;
        var previousLocalMap = _localMap;
        var previousBoxSlots = _boxSlots;
        var previousTempCounter = _tempCounter;

        _currentFunction = funcIR;
        _tempCounter = 0;
        _localMap = new Dictionary<object, int>();
        _boxSlots = new Dictionary<object, int>();
        _currentBlock = funcIR.CreateBlock();

        GenerateStatement(staticBlock.Body);
        funcIR.LocalCount = _tempCounter;
        if (!_currentBlock.EndsInBranch)
            EmitReturnVoid();

        _currentFunction = previousFunction;
        _currentBlock = previousBlock;
        _localMap = previousLocalMap;
        _boxSlots = previousBoxSlots;
        _tempCounter = previousTempCounter;

        return funcIR;
    }

    private void GenerateClassRuntimeInitializer(BoundClassDeclaration cls)
    {
        // Z-D8: inicializadores estáticos intercalados con bloques `static` por
        // posición textual (una sola pasada sobre cls.Members, en orden de
        // declaración). La clave global es la misma que construye BindMemberAccess
        // para campos estáticos ($static:Clase:campo, Binder.cs:3757-3760).
        foreach (var member in cls.Members)
        {
            switch (member)
            {
                case BoundStaticBlock staticBlock:
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 0,
                        $"{staticBlock.ClassName}::static:{staticBlock.Ordinal}"));
                    break;
                case BoundFieldInitializer field when field.Field.IsStatic && field.Initializer != null:
                    GenerateExpression(field.Initializer);
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0,
                        $"$static:{cls.Symbol.Name}:{field.Field.Name}"));
                    break;
            }
        }

        foreach (var member in cls.Members)
        {
            switch (member)
            {
                case BoundMethodDeclaration method:
                    foreach (var decorator in method.Decorators)
                        GenerateDecoratorCall(
                            decorator,
                            TsValueTargetName($"{method.ClassName}::{method.Symbol.RuntimeName ?? method.Symbol.Name}"),
                            "method",
                            method.Symbol.Name,
                            method.Symbol.IsStatic,
                            method.Symbol.IsPrivateName);
                    break;
                case BoundAccessorDeclaration accessor:
                    foreach (var decorator in accessor.Decorators)
                        GenerateDecoratorCall(
                            decorator,
                            TsValueTargetName(accessor.IsGetter
                                ? accessor.Symbol.GetterName ?? $"{accessor.ClassName}::get:{accessor.Symbol.Name}"
                                : accessor.Symbol.SetterName ?? $"{accessor.ClassName}::set:{accessor.Symbol.Name}"),
                            accessor.IsGetter ? "getter" : "setter",
                            accessor.Symbol.Name,
                            accessor.Symbol.IsStatic,
                            accessor.Symbol.IsPrivateName);
                    break;
                case BoundFieldInitializer field:
                    foreach (var decorator in field.Decorators)
                        GenerateDecoratorCall(
                            decorator,
                            field.Field.RuntimeName ?? field.Field.Name,
                            "field",
                            field.Field.Name,
                            field.Field.IsStatic,
                            field.Field.IsPrivateName);
                    break;
            }
        }

        foreach (var decorator in cls.Decorators)
        {
            GenerateDecoratorCall(decorator, cls.Symbol.Name, "class", cls.Symbol.Name, isStatic: false, isPrivate: false);
        }
    }

    private static string TsValueTargetName(string name) => name;

    private void GenerateDecoratorCall(BoundNode decorator, string targetName, string kind, string name, bool isStatic, bool isPrivate)
    {
        GenerateExpression(decorator);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, targetName));
        GenerateDecoratorContext(kind, name, isStatic, isPrivate);
        _currentBlock.Instructions.Add(new Instruction(Opcode.CallDynamic, 2));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
    }

    private void GenerateDecoratorContext(string kind, string name, bool isStatic, bool isPrivate)
    {
        _currentBlock!.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "Object"));

        _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, kind));
        _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "kind"));

        _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, name));
        _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "name"));

        _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, isStatic ? 1 : 0));
        _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "static"));

        _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, isPrivate ? 1 : 0));
        _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "private"));
    }

    private void GenerateStatement(BoundNode node)
    {
        if (_currentFunction!.UsesGeneratorRegions && _currentBlock!.EndsInBranch)
            _currentBlock = _currentFunction.CreateBlock(); // kept only if an explicit edge reaches it
        switch (node)
        {
            case BoundBlockStatement block:
                PreallocateLambdaBoxes(block);
                foreach (var stmt in block.Statements)
                    GenerateStatement(stmt);
                break;
            case BoundClassDeclaration cls:
                // AG: la declaración de clase local emite su inicializador de
                // ejecución en el punto de la declaración (estáticos y bloques
                // `static`, como a nivel superior) y se encola para que
                // `DrainLiftedFunctions` emita sus funciones (.ctor, métodos).
                _liftedClasses.Enqueue(cls);
                GenerateClassRuntimeInitializer(cls);
                break;

            case BoundVariableDeclaration varDecl:
                GenerateVariableDeclaration(varDecl);
                break;

            case BoundExpressionStatement
                { Expression: BoundCallExpression { OrdinaryErrorConstruction: { } pair } initializer }:
                if (!ReferenceEquals(pair, _activeErrorConstruction) ||
                    !ReferenceEquals(pair.Initializer, initializer) || !_errorInitializers.Add(pair))
                    throw new InvalidOperationException("Invalid ordinary Error subclass initialization site");
                EmitLoadThis();
                GenerateExpression(initializer.Arguments[0]);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "message"));
                break;

            case BoundExpressionStatement exprStmt:
                GenerateExpression(exprStmt.Expression);
                // Every expression leaves a value on the stack; discard it so
                // statement-position expressions don't leak slots. (Ciclo 8:
                // las asignaciones también dejan su valor, neto +1.)
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
                break;

            case BoundReturnStatement ret:
                GenerateReturn(ret);
                break;

            case BoundYieldStatement yield:
                GenerateYield(yield);
                break;

            case BoundIfStatement ifStmt:
                GenerateIf(ifStmt);
                break;

            case BoundSwitchStatement switchStmt:
                GenerateSwitch(switchStmt);
                break;

            case BoundWhileStatement whileStmt:
                GenerateWhile(whileStmt);
                break;

            case BoundDoWhileStatement doWhileStmt:
                GenerateDoWhile(doWhileStmt);
                break;

            case BoundForStatement forStmt:
                GenerateFor(forStmt);
                break;

            case BoundLabelledStatement labelled:
                GenerateLabelled(labelled);
                break;

            case BoundBreakStatement breakStmt:
                GenerateBreak(breakStmt.Label);
                break;

            case BoundContinueStatement continueStmt:
                GenerateContinue(continueStmt.Label);
                break;

            case BoundThrowStatement throwStmt:
                GenerateThrow(throwStmt);
                break;

            case BoundTryStatement tryStmt:
                GenerateTry(tryStmt);
                break;

            case BoundFunctionDeclaration func:
                // Local `const f = () => …` — lift to a sibling module function
                // instead of generating inline (which would corrupt state).
                _liftedFunctions.Enqueue(func);
                break;

            default:
                EmitNop();
                break;
        }
    }

    private void GenerateDefaultParameterInitializers(IReadOnlyList<ParameterSymbol> parameters, int argumentOffset)
    {
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            if (!parameter.HasDefault || parameter.DefaultExpression == null)
                continue;

            var nextBlock = _currentFunction!.CreateBlock();
            EmitLoadArg(i + argumentOffset);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            _currentBlock.Instructions.Add(new Instruction(Opcode.CmpStrictEq_Any));
            EmitBranchFalse(nextBlock.Id);
            if (_currentFunction.UsesGeneratorRegions)
            {
                var defaultBlock = _currentFunction.CreateBlock();
                EmitBranch(defaultBlock.Id);
                _currentBlock = defaultBlock;
            }
            GenerateExpression(parameter.DefaultExpression);
            EmitStoreLocal(i + argumentOffset);
            if (_currentFunction.UsesGeneratorRegions)
                EmitBranch(nextBlock.Id);
            _currentBlock = nextBlock;
        }
        for (int i = 0; i < parameters.Count; i++)
        {
            if (parameters[i].Type == TsType.BigInt && !parameters[i].IsRest)
            {
                EmitLoadArg(i + argumentOffset);
                _currentBlock!.Instructions.Add(new Instruction(DynNumericIR.Unary, (int)DynUnaryKind.CoerceBigInt));
                EmitStoreLocal(i + argumentOffset);
            }
        }

    }

    private void GenerateYield(BoundYieldStatement yield)
    {
        if (yield.Value != null)
            GenerateExpression(yield.Value);
        else
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Yield));
    }

    private readonly HashSet<LocalSymbol> _preallocatedBoxes = new(ReferenceEqualityComparer.Instance);

    // `let a = () => b(); let b = () => 1`: `a` captures `b`'s box before `b`'s
    // declaration runs, so captured `let` arrows get their box at block entry.
    private void PreallocateLambdaBoxes(BoundBlockStatement block)
    {
        foreach (var statement in block.Statements)
        {
            if (statement is not BoundVariableDeclaration { Initializer: BoundLambdaExpression, Symbol: { IsConst: false } symbol } ||
                IsModuleGlobalSymbol(symbol))
                continue;
            if (!symbol.IsCaptured)
            {
                // RT-58: a plain slot keeps the previous iteration's closure on block re-entry; reset it
                // to the sentinel, but only when an early read is statically possible.
                if (symbol.NeedsTdzInit)
                {
                    EmitTdzSentinel(symbol);
                    EmitStoreLocal(symbol);
                }
                continue;
            }
            int slot = GetLocalIndex(symbol);
            _boxSlots[SlotKey(symbol)] = slot;
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
            if (symbol.NeedsTdzInit)
            {
                _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
                EmitTdzSentinel(symbol);
                _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
            }
            EmitStoreLocal(slot);
            _preallocatedBoxes.Add(symbol);
        }
    }

    private void EmitTdzSentinel(LocalSymbol symbol)
    {
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, symbol.Name));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Call, 0, 1, TdzOperand.Uninit));
    }

    private void GenerateVariableDeclaration(BoundVariableDeclaration varDecl)
    {
        if (IsModuleGlobalSymbol(varDecl.Symbol))
        {
            if (varDecl.Initializer != null)
                GenerateExpression(varDecl.Initializer);
            else
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Null));
            _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0, GetModuleGlobalKey(varDecl.Symbol)));
            return;
        }

        if (varDecl.Symbol.IsCaptured)
        {
            // Captured local: storage is a heap box shared with the closures.
            int slot = GetLocalIndex(varDecl.Symbol);
            _boxSlots[SlotKey(varDecl.Symbol)] = slot;
            if (_preallocatedBoxes.Remove(varDecl.Symbol))
            {
                // The box was created at block entry so earlier arrows could capture it.
                EmitLoadLocal(slot);
                if (varDecl.Initializer != null)
                    GenerateExpression(varDecl.Initializer);
                else
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Null));
                _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
                return;
            }
            // The initializer may capture this very variable (`let f = () => f()`):
            // the box must be in its slot before the closure is created.
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
            EmitStoreLocal(slot);
            EmitLoadLocal(slot);
            if (varDecl.Initializer != null)
                GenerateExpression(varDecl.Initializer);
            else
                _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Null));
            _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
            return;
        }

        if (varDecl.Initializer != null)
        {
            GenerateExpression(varDecl.Initializer);
            EmitStoreLocal(varDecl.Symbol);
        }
    }

    private void GenerateReturn(BoundReturnStatement ret)
    {
        if (ret.Value != null)
        {
            if (ret.HasExplicitInt64Return && ret.Value is BoundBinaryExpression { IsOrdinarySourcePlus: true } binary)
                GenerateBinary(binary, preserveExplicitInt64Return: true);
            else
                GenerateExpression(ret.Value);
            EmitExit(ExitKind.Return, -1);
        }
        else
        {
            EmitExit(ExitKind.ReturnVoid, -1);
        }
    }

    private void GenerateIf(BoundIfStatement ifStmt)
    {
        GenerateExpression(ifStmt.Condition);

        var thenBlock = _currentFunction!.CreateBlock();
        var elseBlock = ifStmt.ElseBranch != null ? _currentFunction.CreateBlock() : null;
        var continuationBlock = _currentFunction.CreateBlock();

        // Blocks can be created by enclosing control flow before these blocks.
        // Use explicit edges rather than relying on bytecode fallthrough order.
        EmitBranchTrue(thenBlock.Id);
        EmitBranch((elseBlock ?? continuationBlock).Id);

        _currentBlock = thenBlock;
        GenerateStatement(ifStmt.ThenBranch);
        if (!_currentBlock.EndsInBranch)
            EmitBranch(continuationBlock.Id);

        if (ifStmt.ElseBranch != null && elseBlock != null)
        {
            _currentBlock = elseBlock;
            GenerateStatement(ifStmt.ElseBranch);
            if (!_currentBlock.EndsInBranch)
                EmitBranch(continuationBlock.Id);
        }

        _currentBlock = continuationBlock;
    }

    private void GenerateSwitch(BoundSwitchStatement switchStmt)
    {
        var function = _currentFunction!;
        var afterBlock = function.CreateBlock();
        var clauseBlocks = switchStmt.Clauses.Select(_ => function.CreateBlock()).ToList();
        InstallPendingLabel(afterBlock.Id, null);

        // Evaluate the discriminant exactly once. Case expressions are then
        // evaluated in source order, which preserves their side effects.
        GenerateExpression(switchStmt.Expression);
        int discriminantSlot = _tempCounter++;
        EmitStoreLocal(discriminantSlot);

        int defaultClause = -1;
        for (int i = 0; i < switchStmt.Clauses.Count; i++)
        {
            if (switchStmt.Clauses[i].Test == null)
            {
                defaultClause = i;
                continue;
            }

            var nextComparison = function.CreateBlock();
            EmitLoadLocal(discriminantSlot);
            GenerateExpression(switchStmt.Clauses[i].Test!);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.CmpStrictEq_Any));
            EmitBranchTrue(clauseBlocks[i].Id);
            EmitBranch(nextComparison.Id);
            _currentBlock = nextComparison;
        }

        EmitBranch(defaultClause >= 0 ? clauseBlocks[defaultClause].Id : afterBlock.Id);

        _breakTargets.Push(afterBlock.Id);
        try
        {
            for (int i = 0; i < switchStmt.Clauses.Count; i++)
            {
                _currentBlock = clauseBlocks[i];
                foreach (var statement in switchStmt.Clauses[i].Statements)
                    GenerateStatement(statement);

                // Cases fall through unless their body explicitly branches
                // (break, return, throw or continue in an enclosing loop).
                if (!_currentBlock.EndsInBranch)
                {
                    int next = i + 1 < clauseBlocks.Count ? clauseBlocks[i + 1].Id : afterBlock.Id;
                    EmitBranch(next);
                }
            }
        }
        finally
        {
            _breakTargets.Pop();
        }

        _currentBlock = afterBlock;
    }

    private void GenerateWhile(BoundWhileStatement whileStmt)
    {
        var func = _currentFunction!;
        var conditionBlock = func.CreateBlock();
        var bodyBlock = func.CreateBlock();
        var afterBlock = func.CreateBlock();
        InstallPendingLabel(afterBlock.Id, conditionBlock.Id);

        if (!_currentBlock!.EndsInBranch)
            EmitBranch(conditionBlock.Id);

        _currentBlock = conditionBlock;
        GenerateExpression(whileStmt.Condition);
        EmitBranchTrue(bodyBlock.Id);
        EmitBranch(afterBlock.Id);

        _currentBlock = bodyBlock;
        _breakTargets.Push(afterBlock.Id);
        _loopTargets.Push(new LoopTargets(afterBlock.Id, conditionBlock.Id));
        try
        {
            GenerateStatement(whileStmt.Body);
            if (!_currentBlock.EndsInBranch)
                EmitBranch(conditionBlock.Id);
        }
        finally
        {
            _loopTargets.Pop();
            _breakTargets.Pop();
        }

        _currentBlock = afterBlock;
    }

    private void GenerateDoWhile(BoundDoWhileStatement doWhileStmt)
    {
        var func = _currentFunction!;
        var bodyBlock = func.CreateBlock();
        var conditionBlock = func.CreateBlock();
        var afterBlock = func.CreateBlock();
        InstallPendingLabel(afterBlock.Id, conditionBlock.Id);

        if (!_currentBlock!.EndsInBranch)
            EmitBranch(bodyBlock.Id);

        _currentBlock = bodyBlock;
        _breakTargets.Push(afterBlock.Id);
        _loopTargets.Push(new LoopTargets(afterBlock.Id, conditionBlock.Id));
        try
        {
            GenerateStatement(doWhileStmt.Body);
            if (!_currentBlock.EndsInBranch)
                EmitBranch(conditionBlock.Id);
        }
        finally
        {
            _loopTargets.Pop();
            _breakTargets.Pop();
        }

        _currentBlock = conditionBlock;
        GenerateExpression(doWhileStmt.Condition);
        EmitBranchTrue(bodyBlock.Id);
        EmitBranch(afterBlock.Id);

        _currentBlock = afterBlock;
    }

    private void GenerateFor(BoundForStatement forStmt)
    {
        var func = _currentFunction!;
        var conditionBlock = func.CreateBlock();
        var bodyBlock = func.CreateBlock();
        var iteratorBlock = func.CreateBlock();
        var afterBlock = func.CreateBlock();
        InstallPendingLabel(afterBlock.Id, iteratorBlock.Id);

        // RT-48: captured `let` bindings of the header get a fresh box per iteration.
        var perIteration = new List<LocalSymbol>();
        CollectPerIterationBindings(forStmt.Initializer, perIteration);

        if (forStmt.Initializer != null)
            GenerateStatement(forStmt.Initializer);
        EmitCopyBoxes(perIteration);

        if (!_currentBlock!.EndsInBranch)
            EmitBranch(conditionBlock.Id);

        _currentBlock = conditionBlock;
        if (forStmt.Condition != null)
        {
            GenerateExpression(forStmt.Condition);
            EmitBranchTrue(bodyBlock.Id);
            EmitBranch(afterBlock.Id);
        }
        else
        {
            // F: sin condición el bucle es infinito (solo `break`/`return` salen).
            EmitBranch(bodyBlock.Id);
        }

        _currentBlock = bodyBlock;
        _breakTargets.Push(afterBlock.Id);
        _loopTargets.Push(new LoopTargets(afterBlock.Id, iteratorBlock.Id));
        try
        {
            GenerateStatement(forStmt.Body);
            if (!_currentBlock.EndsInBranch)
                EmitBranch(iteratorBlock.Id);
        }
        finally
        {
            _loopTargets.Pop();
            _breakTargets.Pop();
        }

        _currentBlock = iteratorBlock;
        EmitCopyBoxes(perIteration);
        if (forStmt.Iterator != null)
        {
            GenerateExpression(forStmt.Iterator);
            // Ciclo 8: el iterador deja su valor en la pila (i++, llamadas,
            // asignaciones, desestructuraciones); descartarlo para no filtrar
            // un slot por iteración.
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
        }
        EmitBranch(conditionBlock.Id);

        _currentBlock = afterBlock;
    }

    private void CollectPerIterationBindings(BoundNode? node, List<LocalSymbol> bindings)
    {
        switch (node)
        {
            case BoundBlockStatement block:
                foreach (var statement in block.Statements)
                    CollectPerIterationBindings(statement, bindings);
                break;
            case BoundVariableDeclaration { IsLet: true, Symbol: { IsConst: false, IsCaptured: true } symbol }
                when !IsModuleGlobalSymbol(symbol) && !bindings.Contains(symbol):
                bindings.Add(symbol);
                break;
        }
    }

    /// <summary>CreatePerIterationEnvironment: replace each box with a copy holding the current value.</summary>
    private void EmitCopyBoxes(List<LocalSymbol> bindings)
    {
        foreach (var symbol in bindings)
        {
            int slot = GetBoxSlot(symbol);
            var instructions = _currentBlock!.Instructions;
            instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
            instructions.Add(new Instruction(Opcode.Dup));
            EmitLoadLocal(slot);
            instructions.Add(new Instruction(Opcode.LoadField, 0, 0, "v"));
            instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
            EmitStoreLocal(slot);
        }
    }

    private void GenerateLabelled(BoundLabelledStatement labelled)
    {
        if (labelled.Statement is not (BoundWhileStatement or BoundDoWhileStatement or BoundForStatement or BoundSwitchStatement or BoundLabelledStatement or BoundBlockStatement { IsLoopWrapper: true }))
        {
            var after = _currentFunction!.CreateBlock();
            _labelTargets[labelled.Label] = (after.Id, null);
            _currentFunction.TargetTryDepth[after.Id] = _currentFunction.TryStack.Count;
            try
            {
                GenerateStatement(labelled.Statement);
                if (!_currentBlock!.EndsInBranch)
                    EmitBranch(after.Id);
                _currentBlock = after;
            }
            finally { _labelTargets.Remove(labelled.Label); }
            return;
        }

        _pendingLabels.Add(labelled.Label);
        try
        {
            GenerateStatement(labelled.Statement);
        }
        finally
        {
            _pendingLabels.Remove(labelled.Label);
            _labelTargets.Remove(labelled.Label);
        }
    }

    private void InstallPendingLabel(int breakTarget, int? continueTarget)
    {
        var depth = _currentFunction!.TryStack.Count;
        _currentFunction.TargetTryDepth[breakTarget] = depth;
        if (continueTarget != null) _currentFunction.TargetTryDepth[continueTarget.Value] = depth;
        if (_pendingLabels.Count == 0)
            return;

        foreach (var label in _pendingLabels)
            _labelTargets[label] = (breakTarget, continueTarget);
        _pendingLabels.Clear();
    }

    private void GenerateBreak(string? label)
    {
        if (label != null && _labelTargets.TryGetValue(label, out var labelledTarget))
        {
            EmitExit(ExitKind.Break, labelledTarget.BreakTarget);
            return;
        }
        if (_breakTargets.Count == 0)
        {
            throw new InvalidOperationException("'break' emitted outside a loop or switch");
        }

        EmitExit(ExitKind.Break, _breakTargets.Peek());
    }

    private void GenerateContinue(string? label)
    {
        if (label != null && _labelTargets.TryGetValue(label, out var labelledTarget))
        {
            if (labelledTarget.ContinueTarget == null)
                throw new InvalidOperationException($"Label '{label}' does not name an iteration statement");
            EmitExit(ExitKind.Continue, labelledTarget.ContinueTarget.Value);
            return;
        }
        if (_loopTargets.Count == 0)
        {
            throw new InvalidOperationException("'continue' emitted outside a loop");
        }

        EmitExit(ExitKind.Continue, _loopTargets.Peek().ContinueBlockId);
    }

    private void GenerateThrow(BoundThrowStatement throwStmt)
    {
        GenerateExpression(throwStmt.Expression);
        EmitThrow();
    }

    private void GenerateTry(BoundTryStatement tryStmt)
    {
        var func = _currentFunction!;
        if (func.UsesGeneratorRegions)
        {
            GenerateGeneratorTry(tryStmt, func);
            return;
        }
        var handlerBlock = func.CreateBlock();
        var finallyBlock = tryStmt.FinallyBlock != null ? func.CreateBlock() : null;
        var afterBlock = func.CreateBlock();
        var exitBlock = finallyBlock ?? afterBlock;

        // RT-73: return/break/continue leaving this statement go through the context: they pop the handlers
        // still installed and, when there is a finally, run it with a completion record. A try/catch/finally
        // always has one (a second handler covers the catch block, so a throw there still runs the finally); a
        // try/finally without catch only when an exit leaves its try block, otherwise it keeps the legacy layout.
        bool protectCatch = finallyBlock != null && tryStmt.CatchBlock != null;
        bool completion = finallyBlock != null
            && (protectCatch || FinallyJumps.Leaves(tryStmt.TryBlock));
        var ctx = new TryExitContext
        {
            HasCatch = tryStmt.CatchBlock != null,
            HasFinally = finallyBlock != null,
            Finally = finallyBlock,
            UsesCompletion = completion,
            CatchProtected = protectCatch
        };
        if (completion)
            EnsureCompletionSlots(ctx);
        func.TryStack.Add(ctx);
        var finallyHandler = protectCatch ? func.CreateBlock() : null;
        if (finallyHandler != null)
            _currentBlock!.Instructions.Add(new Instruction(Opcode.EnterTry, finallyHandler.Id));

        // Protected region: the VM dispatches thrown values to handlerBlock
        // with the exception value pushed on a stack reset to EnterTry depth.
        _currentBlock!.Instructions.Add(new Instruction(Opcode.EnterTry, handlerBlock.Id));
        GenerateStatement(tryStmt.TryBlock);
        if (!_currentBlock.EndsInBranch)
        {
            _currentBlock.Instructions.Add(new Instruction(Opcode.LeaveTry));
            if (finallyHandler != null)
                _currentBlock.Instructions.Add(new Instruction(Opcode.LeaveTry));
            EmitFinallyCompletion(ctx, ExitKinds.Normal);
            EmitBranch(exitBlock.Id);
        }

        // The handler is popped by the dispatch: from here on this statement installs none.
        ctx.Phase = TryPhase.Catch;
        _currentBlock = handlerBlock;
        if (tryStmt.CatchBlock != null)
        {
            if (tryStmt.CatchVariable is LocalSymbol { IsCaptured: true } capturedCatch)
            {
                // Captured catch parameter: re-home the exception value into a box.
                int catchSlot = GetLocalIndex(capturedCatch);
                int catchTmp = _tempCounter++;
                EmitStoreLocal(catchTmp);
                _boxSlots[SlotKey(capturedCatch)] = catchSlot;
                _currentBlock.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
                _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
                EmitLoadLocal(catchTmp);
                _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
                EmitStoreLocal(catchSlot);
            }
            else if (tryStmt.CatchVariable is LocalSymbol catchLocal)
                EmitStoreLocal(GetLocalIndex(catchLocal));
            else
                _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            GenerateStatement(tryStmt.CatchBlock);
            if (!_currentBlock.EndsInBranch)
            {
                if (finallyHandler != null)
                    _currentBlock.Instructions.Add(new Instruction(Opcode.LeaveTry));
                EmitFinallyCompletion(ctx, ExitKinds.Normal);
                EmitBranch(exitBlock.Id);
            }
            if (finallyHandler != null)
            {
                // A throw from the catch block lands here, with the finally handler popped by the dispatch.
                _currentBlock = finallyHandler;
                EmitFinallyCompletion(ctx, ExitKinds.Throw, storeExceptionOnStack: true);
                EmitBranch(finallyBlock!.Id);
            }
        }
        else if (completion)
        {
            // try/finally without catch, completion shape: record the exception and go to the single finally.
            EmitFinallyCompletion(ctx, ExitKinds.Throw, storeExceptionOnStack: true);
            EmitBranch(finallyBlock!.Id);
        }
        else
        {
            // try/finally without catch: run finally, then rethrow the value. This copy belongs to
            // the exception path: its own return/break/continue leave through the enclosing statements.
            func.TryStack.RemoveAt(func.TryStack.Count - 1);
            // A finally that can jump out of itself (return/break/continue) must not run with the
            // exception on the operand stack: the jump would unbalance it (TS4001), so it is spilled.
            if (FinallyJumps.Leaves(tryStmt.FinallyBlock))
            {
                int thrownTmp = _tempCounter++;
                EmitStoreLocal(thrownTmp);
                GenerateStatement(tryStmt.FinallyBlock!);
                if (!_currentBlock.EndsInBranch)
                {
                    EmitLoadLocal(thrownTmp);
                    EmitThrow();
                }
            }
            else
            {
                if (tryStmt.FinallyBlock != null)
                    GenerateStatement(tryStmt.FinallyBlock);
                EmitThrow();
            }
        }
        if (func.TryStack.Count > 0 && ReferenceEquals(func.TryStack[^1], ctx))
            func.TryStack.RemoveAt(func.TryStack.Count - 1);

        if (finallyBlock != null)
        {
            // The finally body runs with this statement already popped: its own exits go to the outer ones
            // and override the pending completion.
            _currentBlock = finallyBlock;
            GenerateStatement(tryStmt.FinallyBlock!);
            if (!_currentBlock.EndsInBranch)
            {
                if (completion)
                    EmitFinallyDispatch(ctx, func.TryStack.Count, afterBlock);
                else
                    EmitBranch(afterBlock.Id);
            }
        }

        _currentBlock = afterBlock;
    }

    // ---- RT-73: structured exits (return / break / continue) out of try statements ----

    private void EmitFinallyCompletion(TryExitContext ctx, int kind, bool storeExceptionOnStack = false)
    {
        if (!ctx.UsesCompletion)
            return;
        if (storeExceptionOnStack)
            EmitStoreLocal(ctx.ValueSlot);
        EmitLoadConst(kind);
        EmitStoreLocal(ctx.KindSlot);
    }

    private void EnsureCompletionSlots(TryExitContext ctx)
    {
        if (ctx.KindSlot >= 0) return;
        ctx.KindSlot = _tempCounter++;
        ctx.ValueSlot = _tempCounter++;
    }

    private void EmitExit(ExitKind kind, int target)
    {
        var func = _currentFunction!;
        EmitExit(kind, target, func.TryStack.Count - 1);
    }

    /// <summary>
    /// Leave the try statements with index &lt;= <paramref name="from"/> up to the target of a return/break/continue
    /// (a return leaves them all; for a return the value is on the stack). Handlers still installed are popped with
    /// LeaveTry; at the first statement with a finally the exit is recorded in its completion record and branches
    /// to the finally, which resumes it (through the same routine, one level further out) when it ends.
    /// </summary>
    private void EmitExit(ExitKind kind, int target, int from)
    {
        var func = _currentFunction!;
        var stack = func.TryStack;
        bool isReturn = kind is ExitKind.Return or ExitKind.ReturnVoid;
        int floor = isReturn ? 0 : func.TargetTryDepth.GetValueOrDefault(target, 0);
        int pops = 0;
        for (int i = from; i >= floor; i--)
        {
            var ctx = stack[i];
            pops += ctx.ActiveHandlers;
            if (!ctx.HasFinally) continue;
            if (!ctx.UsesCompletion)
                throw new InvalidOperationException("RT-73: an exit crosses a try/finally that was not given a completion record");

            int id = ctx.Exits.FindIndex(e => e.Kind == kind && e.Target == target);
            if (id < 0) { ctx.Exits.Add(new PendingExit(kind, target)); id = ctx.Exits.Count - 1; }
            if (kind == ExitKind.Return) EmitStoreLocal(ctx.ValueSlot);
            for (int k = 0; k < pops; k++)
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LeaveTry));
            EmitLoadConst(id + ExitKinds.FirstExit);
            EmitStoreLocal(ctx.KindSlot);
            EmitBranch(ctx.Finally!.Id);
            return;
        }

        if (isReturn)
        {
            if (kind == ExitKind.Return) EmitReturn(); else EmitReturnVoid();
            return;
        }
        for (int k = 0; k < pops; k++)
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LeaveTry));
        EmitBranch(target);
    }

    // End of a finally block entered through the completion shape: resume the recorded completion.
    private void EmitFinallyDispatch(TryExitContext ctx, int outerDepth, BasicBlock afterBlock)
    {
        var func = _currentFunction!;
        void Test(int kindId, Action arm)
        {
            var hit = func.CreateBlock();
            var next = func.CreateBlock();
            EmitLoadLocal(ctx.KindSlot);
            EmitLoadConst(kindId);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.CmpEq_I32));
            EmitBranchTrue(hit.Id);
            EmitBranch(next.Id);
            _currentBlock = hit;
            arm();
            _currentBlock = next;
        }

        Test(ExitKinds.Throw, () =>
        {
            EmitLoadLocal(ctx.ValueSlot);
            EmitThrow();
        });
        for (int i = 0; i < ctx.Exits.Count; i++)
        {
            var exit = ctx.Exits[i];
            Test(i + ExitKinds.FirstExit, () =>
            {
                if (exit.Kind == ExitKind.Return) EmitLoadLocal(ctx.ValueSlot);
                EmitExit(exit.Kind, exit.Target, outerDepth - 1);
            });
        }
        EmitBranch(afterBlock.Id);
    }

    private void GenerateExpression(BoundNode expr)
    {
        if (_chainTemps.Count > 0 && _chainTemps.TryGetValue(expr, out int testedSlot))
        {
            EmitLoadLocal(testedSlot);
            return;
        }
        if (StartsOptionalChain(expr))
        {
            GenerateOptionalChain(expr);
            return;
        }
        switch (expr)
        {
            case BoundTemplateObject template:
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadTemplateObject, 0, 0,
                    TemplateDescriptor.Encode(template.Segments)));
                break;
            case BoundLiteralExpression lit:
                GenerateLiteral(lit);
                break;
            case BoundVariableExpression varExpr:
                GenerateVariableLoad(varExpr);
                break;
            case BoundBinaryExpression bin:
                GenerateBinary(bin);
                break;
            case BoundUnaryExpression unary:
                GenerateUnary(unary);
                break;
            case BoundCallExpression call:
                GenerateCall(call);
                break;
            case BoundAssignmentExpression assign:
                GenerateAssignment(assign);
                break;
            case BoundDestructuringAssignmentExpression destructuringAssign:
                GenerateDestructuringAssignment(destructuringAssign);
                break;
            case BoundThisExpression thisExpression:
                EmitBoundReceiver(thisExpression.Receiver);
                break;
            case BoundSuperExpression superExpression:
                EmitSuperReceiver(superExpression);
                break;
            case BoundMemberAccessExpression member:
                GenerateMemberAccess(member);
                break;
            case BoundNewExpression newExpr:
                GenerateNew(newExpr);
                break;
            case BoundObjectLiteralExpression objLit:
                GenerateObjectLiteral(objLit);
                break;
            case BoundArrayLiteralExpression arrLit:
                GenerateArrayLiteral(arrLit);
                break;
            case BoundSpreadExpression spread:
                GenerateExpression(spread.Expression);
                break;
            case BoundRegexLiteralExpression regex:
                _currentBlock!.Instructions.Add(new Instruction(
                    Opcode.LoadConst_Regex, 0, 0, $"{regex.Pattern}\0{regex.Flags}"));
                break;
            case BoundIndexExpression indexExpr:
                GenerateIndex(indexExpr, ordinaryKey: indexExpr.IsSourceIndexRead && !IsFixedLiteralIndexKey(indexExpr.Index));
                break;
            case BoundEnumerateKeysExpression enumerateKeys:
                GenerateExpression(enumerateKeys.Operand);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.EnumerateKeys));
                break;
            case BoundArraySliceExpression slice:
                GenerateExpression(slice.Source);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.ArraySliceFrom, slice.Start));
                break;
            case BoundNormalizeObjectRestKeyExpression normalize:
                GenerateExpression(normalize.Source);
                GenerateExpression(normalize.RawKey);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.NormalizeObjectRestKey));
                break;
            case BoundLoadObjectRestKeyExpression scopedRead:
                GenerateExpression(scopedRead.Source);
                GenerateExpression(scopedRead.RawKey);
                GenerateExpression(scopedRead.NormalizedKey);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadObjectRestKey));
                break;
            case BoundObjectRestExpression rest:
                GenerateExpression(rest.Source);
                if (rest.ScopedExcludedKeys is { } scopedKeys)
                {
                    foreach (var key in scopedKeys) GenerateExpression(key);
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.ObjectRestComputed, scopedKeys.Count));
                }
                else
                {
                    foreach (var key in rest.ExcludedKeys)
                        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, key));
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.ObjectRest, rest.ExcludedKeys.Count));
                }
                break;
            case BoundIterOpExpression iterOp:
                GenerateExpression(iterOp.Operand);
                _currentBlock!.Instructions.Add(new Instruction(IterIROpcodes.Op, iterOp.Op));
                break;
            case BoundIterableValuesExpression iterable:
                GenerateExpression(iterable.Source);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.IterableValues));
                break;
            case BoundSequenceExpression sequence:
                for (int i = 0; i < sequence.Expressions.Count; i++)
                {
                    GenerateExpression(sequence.Expressions[i]);
                    if (i < sequence.Expressions.Count - 1)
                        _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
                }
                break;
            case BoundConditionalExpression cond:
                GenerateConditional(cond);
                break;
            case BoundLambdaExpression lambda:
                _liftedFunctions.Enqueue(lambda.Function);
                if (lambda.Function.CapturedVariables.Count > 0)
                    EmitClosureCreation(lambda.Function.Symbol.EmitName,
                        lambda.Function.CapturedVariables.ToList());
                else
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, lambda.Function.Symbol.EmitName));
                break;
            case BoundClassExpression classExpression:
                _liftedClasses.Enqueue(classExpression.Declaration);
                // AG: los estáticos de la expresión de clase corren al evaluarla
                // (AG-D4), y su valor es el constructor, como una clase declarada
                // como valor (W-7). El `LoadConst_String` anterior filtraba el
                // nombre interno como valor (`typeof` → "string").
                GenerateClassRuntimeInitializer(classExpression.Declaration);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0,
                    $"{classExpression.Declaration.Symbol.Name}::.ctor"));
                break;
            case BoundCastExpression cast:
                GenerateExpression(cast.Operand);
                if (cast.RequiresNonNullish) EmitRequireNonNullish();
                if (cast.CoercesToBigInt)
                    _currentBlock!.Instructions.Add(new Instruction(DynNumericIR.Unary, (int)DynUnaryKind.CoerceBigInt));
                else if (cast.TruncatesToInteger)
                    _currentBlock!.Instructions.Add(new Instruction(DynNumericIR.Unary,
                        (int)(cast.Type == TsType.Int32 ? DynUnaryKind.ToInt32 : DynUnaryKind.TruncInt64)));
                break;
            case BoundTypeofExpression typeofExpr:
                GenerateExpression(typeofExpr.Operand);
                if (typeofExpr.KnownTag is { } knownTag)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
                    _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, knownTag));
                }
                else
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.TypeOf));
                }
                break;
            case BoundVoidExpression voidExpr:
                GenerateExpression(voidExpr.Operand);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
                _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
                break;
            case BoundDeleteFieldExpression deleteField:
            {
                GenerateExpression(deleteField.Object);
                if (deleteField.IsNullConditional)
                {
                    var func = _currentFunction!;
                    var nullBlock = func.CreateBlock();
                    var doDeleteBlock = func.CreateBlock();
                    var endBlock = func.CreateBlock();

                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                    _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
                    EmitBranchTrue(nullBlock.Id);
                    EmitBranch(doDeleteBlock.Id);

                    _currentBlock = nullBlock;
                    _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
                    _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
                    _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, 1));
                    EmitBranch(endBlock.Id);

                    _currentBlock = doDeleteBlock;
                    _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.DeleteField, 0, 0, deleteField.FieldName)
                    { AllowOrdinaryOwnDelete = deleteField.AllowOrdinaryOwnDelete });
                    EmitBranch(endBlock.Id);

                    _currentBlock = endBlock;
                }
                else
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.DeleteField, 0, 0, deleteField.FieldName)
                    { AllowOrdinaryOwnDelete = deleteField.AllowOrdinaryOwnDelete });
                }
                break;
            }
            case BoundDeleteIndexExpression deleteIndex:
            {
                GenerateExpression(deleteIndex.Object);
                if (!deleteIndex.IsNullConditional)
                {
                    GenerateExpression(deleteIndex.Index);
                    EmitDeleteIndex(deleteIndex.IsMapStorage, IsEligibleErasedMapIndex(deleteIndex.Object.Type, deleteIndex.Index),
                        deleteIndex.AllowOrdinaryOwnDelete);
                    break;
                }

                var func = _currentFunction!;
                var nullBlock = func.CreateBlock();
                var doDeleteBlock = func.CreateBlock();
                var endBlock = func.CreateBlock();

                // NullCheck peeks at the receiver; BranchTrue consumes only the condition.
                _currentBlock!.Instructions.Add(new Instruction(Opcode.NullCheck));
                EmitBranchTrue(nullBlock.Id);
                EmitBranch(doDeleteBlock.Id);

                _currentBlock = nullBlock;
                _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
                _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, 1));
                EmitBranch(endBlock.Id);

                _currentBlock = doDeleteBlock;
                GenerateExpression(deleteIndex.Index);
                EmitDeleteIndex(deleteIndex.IsMapStorage, IsEligibleErasedMapIndex(deleteIndex.Object.Type, deleteIndex.Index),
                        deleteIndex.AllowOrdinaryOwnDelete);
                EmitBranch(endBlock.Id);

                _currentBlock = endBlock;
                break;
            }
            case BoundDeleteNonReferenceExpression deleteNonRef:
                GenerateExpression(deleteNonRef.Operand);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, 0));
                break;
            case BoundArrayConstructionExpression arrCtor:
                if (arrCtor.PacksNativeSpread)
                {
                    GenerateArgumentArray(arrCtor.Arguments);
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 1, "Array::<ctor-spread>"));
                }
                else
                {
                    foreach (var arg in arrCtor.Arguments)
                        GenerateExpression(arg);
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, arrCtor.Arguments.Count, "Array::ctor"));
                }
                break;
            case BoundAwaitExpression awaitExpr:
                GenerateExpression(awaitExpr.Expression);
                EmitAwait();
                break;
            default:
                EmitNop();
                break;
        }
    }

    private void GenerateArrayLiteral(BoundArrayLiteralExpression arrLit)
    {
        if (arrLit.Elements.Any(element => element is BoundSpreadExpression))
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NewArray, 0));
            foreach (var element in arrLit.Elements)
            {
                _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
                if (element is BoundSpreadExpression spread)
                {
                    GenerateExpression(spread.Expression);
                    _currentBlock.Instructions.Add(new Instruction(Opcode.ArrayAppendSpread));
                }
                else
                {
                    GenerateExpression(element);
                    _currentBlock.Instructions.Add(new Instruction(Opcode.ArrayAppend));
                }
            }
            return;
        }

        foreach (var element in arrLit.Elements)
            GenerateExpression(element);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.NewArray, arrLit.Elements.Count));
    }

    private void GenerateConditional(BoundConditionalExpression cond)
    {
        var func = _currentFunction!;
        var trueBlock = func.CreateBlock();
        var falseBlock = func.CreateBlock();
        var mergeBlock = func.CreateBlock();

        GenerateExpression(cond.Condition);
        EmitBranchTrue(trueBlock.Id);
        EmitBranch(falseBlock.Id);

        _currentBlock = trueBlock;
        GenerateExpression(cond.WhenTrue);
        EmitBranch(mergeBlock.Id);

        _currentBlock = falseBlock;
        GenerateExpression(cond.WhenFalse);
        EmitBranch(mergeBlock.Id);

        _currentBlock = mergeBlock;
    }

    private void GenerateLiteral(BoundLiteralExpression lit)
    {
        var type = GetRuntimeType(lit.Type);
        switch (type)
        {
            case TsPrimitiveType { IsNumericType: true } p:
                if (type == TsType.Int32 || type == TsType.Int16 || type == TsType.Int8)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_I32, Convert.ToInt32(lit.Value)));
                }
                else if (type == TsType.Int64)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_I64, 0, 0, Convert.ToInt64(lit.Value)));
                }
                else if (type == TsType.UInt64)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_U64, 0, 0, Convert.ToUInt64(lit.Value)));
                }
                else if (type == TsType.BigInt)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_BigInt, 0, 0, lit.Value is IFormattable bigText ? bigText.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : lit.Value?.ToString() ?? "0"));
                }
                else if (type == TsType.Float32)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_F32, 0, 0, Convert.ToSingle(lit.Value)));
                }
                else if (type == TsType.Decimal)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Decimal, 0, 0, Convert.ToDecimal(lit.Value)));
                }
                else
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_F64, 0, 0, Convert.ToDouble(lit.Value)));
                }
                break;
            case TsPrimitiveType { Name: "string" }:
                string text = lit.Value is IFormattable literalText ? literalText.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : lit.Value?.ToString() ?? "";
                if (lit.IsTemplateText && TemplateDescriptor.HasUnpairedSurrogate(text))
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadTemplateText, 0, 0,
                        TemplateDescriptor.Encode([("", text)])));
                else
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, text));
                break;
            case TsPrimitiveType { Name: "bool" }:
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, Convert.ToBoolean(lit.Value) ? 1 : 0));
                break;
            case TsPrimitiveType { Name: "void" }:
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
                break;
            case TsUndefinedType:
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
                break;
            default:
                if (lit.Value == null)
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Null));
                else
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, lit.Value is IFormattable other ? other.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : lit.Value.ToString()));
                break;
        }
    }

    private void GenerateVariableLoad(BoundVariableExpression varExpr, bool allowNumberLoad = true)
    {
        GenerateVariableLoadUnchecked(varExpr, allowNumberLoad);
        if (varExpr.TdzRead)
        {
            // RT-58: possibly uninitialised `let` arrow read as a value: ReferenceError at the read.
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, varExpr.Symbol.Name));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Call, 0, 2, TdzOperand.Check));
        }
    }

    private void GenerateVariableLoadUnchecked(BoundVariableExpression varExpr, bool allowNumberLoad = true)
    {
        if (varExpr.Symbol is LocalSymbol { ConstantInitializer: BoundNode exportedConstant }
            && IsCompileTimeConstant(exportedConstant))
        {
            GenerateExpression(exportedConstant);
            return;
        }

        if (varExpr.Symbol is LocalSymbol moduleGlobal && IsModuleGlobalSymbol(moduleGlobal))
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadGlobal, 0, 0, GetModuleGlobalKey(moduleGlobal)));
            return;
        }

        if (_moduleConstantInitializers.TryGetValue(varExpr.Symbol, out var moduleConstant))
        {
            GenerateExpression(moduleConstant);
            return;
        }

        if (IsBoxedSymbol(varExpr.Symbol))
        {
            EmitLoadLocal(GetBoxSlot(varExpr.Symbol));
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, "v"));
            return;
        }

        if (varExpr.Symbol is LocalSymbol local)
        {
            int localIndex = GetLocalIndex(local);
            EmitLoadLocal(localIndex);
        }
        else if (varExpr.Symbol is ParameterSymbol param)
        {
            int paramIndex = GetParameterIndex(param);
            if (paramIndex < 0)
                throw new InvalidOperationException(
                    $"Parameter '{param.Name}' is not visible in function '{_currentFunction?.Name}'");
            EmitLoadArg(paramIndex);
        }
        else if (varExpr.Symbol is FunctionSymbol fn)
        {
            if (varExpr.IsNativeBigIntRoot)
            {
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, BigIntValueOperand.Acquire));
                return;
            }
            if (varExpr.IsNativeStringRoot)
            {
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, StringValueOperand.Acquire));
                return;
            }

            // A function referenced as a value (passed as a callback); if it
            // captures, materialize the closure with the current boxes.
            var target = fn.EmitName;
            if (_capturesByFunction.TryGetValue(target, out var captured))
                EmitClosureCreation(target, captured);
            else
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, target)
                {
                    NumberSite = allowNumberLoad && varExpr.NativeNumberOrigin == NumberOrigin.LoadNumber
                        ? NumberSiteKind.LoadNumber : NumberSiteKind.None
                });
        }
        else if (varExpr.Symbol is ClassSymbol cls)
        {
            // Ciclo 10 (W, W-7): la clase como valor es su constructor.
            // `NewObject` no pasa por aquí (toma el nombre de tipo como
            // operando), así que esta rama solo cubre la clase como valor
            // (argumento, alias, retorno, `typeof`, `===`).
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, $"{cls.Name}::.ctor"));
        }
    }

    private void GenerateBinary(BoundBinaryExpression bin, Action? emitLeft = null,
        bool preserveExplicitInt64Return = false)
    {
        if (bin.InstanceofDeclaration is { } declaration)
        {
            GenerateExpression(bin.Left);
            _currentBlock!.Instructions.Add(new Instruction(DeclaredClassIROpcodes.Test, _declaredClassRows[declaration]));
            return;
        }

        if (bin.Operator == TokenKind.InstanceofKeyword && (bin.InstanceofClass != null || bin.InstanceofBuiltin != null))
        {
            GenerateExpression(bin.Left);
            string target = bin.InstanceofBuiltin ?? (_laneKeys.TryGetValue(bin.InstanceofClass!, out var laneKey)
                ? laneKey : bin.InstanceofClass!.ClassType.Name);
            _usesClassLineage = true;
            _currentBlock!.Instructions.Add(new Instruction(ClassLineageIROpcodes.Test, 0, 0, target));
            return;
        }

        if (bin.Operator == TokenKind.QuestionQuestion)
        {
            GenerateNullishCoalescing(bin);
            return;
        }

        if (bin.Operator == TokenKind.InKeyword)
        {
            GenerateInOperator(bin);
            return;
        }

        // `&&` and `||` must short-circuit: the right operand may have host
        // side effects that TypeScript semantics require skipping.
        if (bin.Operator is TokenKind.AmpersandAmpersand or TokenKind.PipePipe)
        {
            var func = _currentFunction!;
            var rhsBlock = func.CreateBlock();
            var endBlock = func.CreateBlock();

            GenerateExpression(bin.Left);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            if (bin.Operator == TokenKind.AmpersandAmpersand)
            {
                EmitBranchFalse(endBlock.Id);
            }
            else
            {
                EmitBranchTrue(endBlock.Id);
            }
            EmitBranch(rhsBlock.Id);

            _currentBlock = rhsBlock;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            GenerateExpression(bin.Right);
            EmitBranch(endBlock.Id);

            _currentBlock = endBlock;
            return;
        }

        if (emitLeft is null)
            GenerateExpression(bin.Left);
        else
            emitLeft();
        GenerateExpression(bin.Right);

        var leftType = GetRuntimeType(bin.Left.Type);
        var rightType = GetRuntimeType(bin.Right.Type);
        var operandType = leftType is TsAnyType ? rightType : leftType;
        bool dynAny = false;
        if (bin.Operator is TokenKind.TripleEquals or TokenKind.StrictNotEquals or TokenKind.DoubleEquals or TokenKind.NotEquals &&
            (leftType is TsNullType or TsUndefinedType || rightType is TsNullType or TsUndefinedType))
        {
            operandType = TsType.Any; // never a numeric compare against a null/undefined literal
        }
        else if (bin.Operator == TokenKind.Plus && (leftType == TsType.String || rightType == TsType.String))
        {
            operandType = TsType.String;
        }
        else if (bin.Operator is TokenKind.TripleEquals or TokenKind.StrictNotEquals &&
            ((leftType == TsType.BigInt) != (rightType == TsType.BigInt)) && leftType.IsNumeric && rightType.IsNumeric)
        {
            // strict equality between a bigint and a number is never true
            operandType = TsType.Any;
        }
        else if (bin.Operator is TokenKind.TripleEquals or TokenKind.StrictNotEquals &&
            (leftType is TsAnyType || rightType is TsAnyType))
        {
            operandType = TsType.Any;
        }
        else if (bin.Operator is TokenKind.DoubleEquals or TokenKind.NotEquals &&
            (leftType is TsAnyType || rightType is TsAnyType) &&
            ((leftType is TsAnyType || leftType.IsNumeric || leftType == TsType.BigInt) &&
             (rightType is TsAnyType || rightType.IsNumeric || rightType == TsType.BigInt)))
        {
            operandType = TsType.Any;
        }
        // Dynamic (host) operands carry their width at runtime; compute in the
        // widest integer form so an int64 payload never truncates through i32 ops.
        else if ((leftType is TsAnyType || rightType is TsAnyType) &&
            (operandType == TsType.Int32 || operandType is TsAnyType || operandType == TsType.BigInt || operandType == TsType.UInt64 ||
             ((operandType == TsType.Float64 || operandType == TsType.Number || operandType == TsType.Float32) && (bin.Operator != TokenKind.Plus || !bin.IsOrdinarySourcePlus))))
        {
            operandType = TsType.Int64;
            dynAny = true;
        }
        else if (leftType.IsNumeric && rightType.IsNumeric)
        {
            // Mixed widths compute in the wider representation (int literal
            // against a `number` variable must not truncate to i32 ops).
            operandType = Binder.WiderNumeric(leftType, rightType);
            if (bin.Operator is TokenKind.Slash or TokenKind.Percent &&
                Binder.IsIntegerClass(leftType) && Binder.IsIntegerClass(rightType))
            {
                operandType = TsType.Int64;
                dynAny = true;
            }
        }
        if (operandType == TsType.Float32 && bin.Operator == TokenKind.Percent)
            operandType = TsType.Float64; // no Mod_F32: fmod in double, IEEE (x % 0 is NaN)
        var opcode = InferBinaryOpcode(operandType, bin.Operator);
        if (opcode == Opcode.Nop)
            throw new InvalidOperationException(
                $"Unsupported binary operator '{bin.Operator}' for operand type '{operandType}'");
        if (bin.IsOrdinarySourcePlus && emitLeft is null &&
            !(preserveExplicitInt64Return && opcode == Opcode.Add_I64) &&
            (leftType is TsAnyType || rightType is TsAnyType) &&
            IsOrdinaryPlusStaticType(leftType) && IsOrdinaryPlusStaticType(rightType))
        {
            // Retain the actual legacy lane for any pair of carriers outside
            // the scoped primitive contract.
            OrdinaryPlusFallback? fallback = opcode switch
            {
                Opcode.Add_I64 => OrdinaryPlusFallback.Int64,
                Opcode.Add_F64 => OrdinaryPlusFallback.Float64,
                Opcode.ConcatString => OrdinaryPlusFallback.Concat,
                _ => null
            };
            if (fallback is { } mode)
            {
                _currentBlock!.Instructions.Add(new Instruction(OrdinaryPlusIR.Add, (int)mode));
                return;
            }
        }
        if (dynAny)
        {
            DynBinaryKind? dk = opcode switch
            {
                Opcode.Sub_I64 => DynBinaryKind.Sub,
                Opcode.Mul_I64 => DynBinaryKind.Mul,
                Opcode.Div_I64 => DynBinaryKind.Div,
                Opcode.Mod_I64 => DynBinaryKind.Mod,
                Opcode.CmpLt_I64 => DynBinaryKind.Lt,
                Opcode.CmpLe_I64 => DynBinaryKind.Le,
                Opcode.CmpGt_I64 => DynBinaryKind.Gt,
                Opcode.CmpGe_I64 => DynBinaryKind.Ge,
                Opcode.Add_I64 when !preserveExplicitInt64Return => DynBinaryKind.AddPlus,
                _ => null
            };
            if (dk is { } kind)
            {
                _currentBlock!.Instructions.Add(new Instruction(DynNumericIR.Binary, (int)kind));
                return;
            }
        }
        _currentBlock!.Instructions.Add(new Instruction(opcode));
    }

    private static bool IsOrdinaryPlusStaticType(TsType type) =>
        type is TsAnyType || type == TsType.String || type == TsType.Int32 ||
        type == TsType.Number || type == TsType.Float64;

    private void GenerateInOperator(BoundBinaryExpression bin)
    {
        if (bin.Left is BoundLiteralExpression { Value: string propertyName })
        {
            GenerateExpression(bin.Right);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.HasFieldLiteral, 0, 0, propertyName));
            return;
        }

        if (!bin.HasOrdinaryInReceiver)
            throw new InvalidOperationException("The 'in' operator currently requires a string literal property name");

        GenerateExpression(bin.Left);
        GenerateExpression(bin.Right);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.HasFieldLiteral) { IsOrdinaryIn = true });
    }

    // RT-26: a union/nullable containing bigint or uint64 negates dynamically (carrier decides), never via Neg_F64.
    private static bool UnionHasBigIntClass(TsType type) => type switch
    {
        TsUnionType u => u.Types.Any(t => GetRuntimeType(t) is TsPrimitiveType { Name: "bigint" or "uint64" } || UnionHasBigIntClass(t)),
        TsNullableType n => GetRuntimeType(n.ElementType) is TsPrimitiveType { Name: "bigint" or "uint64" } || UnionHasBigIntClass(n.ElementType),
        _ => false
    };

    private static TsType GetRuntimeType(TsType type) =>
        type is TsLiteralType literal ? literal.BaseType : type;

    private void GenerateNullishCoalescing(BoundBinaryExpression bin)
    {
        var func = _currentFunction!;
        var rightBlock = func.CreateBlock();
        var keepLeftBlock = func.CreateBlock();
        var endBlock = func.CreateBlock();

        GenerateExpression(bin.Left);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
        EmitBranchTrue(rightBlock.Id);
        EmitBranch(keepLeftBlock.Id);

        _currentBlock = rightBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // duplicated left
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // original left
        GenerateExpression(bin.Right);
        EmitBranch(endBlock.Id);

        _currentBlock = keepLeftBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // duplicated left
        EmitBranch(endBlock.Id);

        _currentBlock = endBlock;
    }

    private void GenerateUnary(BoundUnaryExpression unary)
    {
        if (unary.Operator is TokenKind.PlusPlus or TokenKind.MinusMinus)
        {
            GenerateIncrement(unary);
            return;
        }

        GenerateExpression(unary.Operand);

        if (unary.Operator == TokenKind.Minus &&
            (GetRuntimeType(unary.Operand.Type) is TsAnyType || UnionHasBigIntClass(unary.Operand.Type)))
        {
            _currentBlock!.Instructions.Add(new Instruction(DynNumericIR.Unary, (int)DynUnaryKind.Neg));
            return;
        }

        var operandRt = GetRuntimeType(unary.Operand.Type);
        bool bigClass = operandRt == TsType.BigInt || operandRt == TsType.UInt64;
        var opcode = unary.Operator switch
        {
            TokenKind.Minus when bigClass => Opcode.Neg_I64,
            TokenKind.Minus => unary.Operand.Type == TsType.Int32 ? Opcode.Neg_I32 :
                              unary.Operand.Type == TsType.Int64 ? Opcode.Neg_I64 :
                              unary.Operand.Type == TsType.Float32 ? Opcode.Neg_F32 :
                              unary.Operand.Type == TsType.Decimal ? Opcode.Neg_Decimal : Opcode.Neg_F64,
            TokenKind.Bang => Opcode.Not_Bool,
            TokenKind.Tilde => unary.Operand.Type == TsType.Int64 ? Opcode.Not_I64 :
                               bigClass
                                   ? Opcode.Not_U64
                                   : Opcode.Not_I32,
            TokenKind.Plus => Opcode.Nop,
            _ => Opcode.Nop
        };
        if (opcode != Opcode.Nop)
            _currentBlock!.Instructions.Add(new Instruction(opcode));
    }

    private void GenerateIncrement(BoundUnaryExpression unary)
    {
        if (unary.Operand is BoundVariableExpression target &&
            target.Symbol is (LocalSymbol or ParameterSymbol))
        {
            if (target.Symbol is LocalSymbol moduleGlobal && IsModuleGlobalSymbol(moduleGlobal))
            {
                // Ciclo 10 (X): la global de módulo vive en la tabla de
                // globales, no en el frame. Misma disciplina de pila que el
                // campo estático de GenerateMemberIncrement: prefijo deja el
                // valor nuevo, postfijo deja el valor viejo; en posición de
                // sentencia lo descarta el Pop de GenerateStatement.
                string key = GetModuleGlobalKey(moduleGlobal);
                var globalAddOp = IncrementAddOp(moduleGlobal.Type, unary.Operator);
                bool globalIsInt64 = moduleGlobal.Type == TsType.Int64;
                bool globalIsFloat = moduleGlobal.Type == TsType.Float64 || moduleGlobal.Type == TsType.Number || moduleGlobal.Type == TsType.Float32;

                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadGlobal, 0, 0, key));
                if (unary.IsPrefix)
                {
                    EmitConstOne(globalIsInt64, globalIsFloat);
                    _currentBlock!.Instructions.Add(AddStep(globalAddOp));
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                }
                else
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                    EmitConstOne(globalIsInt64, globalIsFloat);
                    _currentBlock!.Instructions.Add(AddStep(globalAddOp));
                }
                _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0, key));
                return;
            }

            if (IsBoxedSymbol(target.Symbol))
            {
                GenerateBoxedIncrement(unary, target.Symbol);
                return;
            }

            int slot = target.Symbol is LocalSymbol local
                ? GetLocalIndex(local)
                : GetParameterIndex((ParameterSymbol)target.Symbol);

            var slotType = target.Symbol.Type;
            bool isInt64 = slotType == TsType.Int64;
            bool isFloat = slotType == TsType.Float64 || slotType == TsType.Number || slotType == TsType.Float32;
            var addOp = IncrementAddOp(slotType, unary.Operator);

            EmitLoadLocal(slot);
            if (unary.IsPrefix)
            {
                EmitConstOne(isInt64, isFloat);
                _currentBlock!.Instructions.Add(AddStep(addOp));
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                EmitStoreLocal(slot);
            }
            else
            {
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                EmitConstOne(isInt64, isFloat);
                _currentBlock!.Instructions.Add(AddStep(addOp));
                EmitStoreLocal(slot);
            }
            return;
        }

        if (unary.Operand is BoundMemberAccessExpression { IsNullConditional: false, Member: PropertySymbol
                { HasGetter: true, HasSetter: true } } accessorMember)
        {
            GenerateAccessorIncrement(unary, accessorMember);
            return;
        }

        if (unary.Operand is BoundMemberAccessExpression member &&
            !member.IsNullConditional &&
            IsWritableFieldMember(member.Member))
        {
            GenerateMemberIncrement(unary, member);
            return;
        }

        if (unary.Operand is BoundIndexExpression index && !index.IsNullConditional)
        {
            GenerateIndexIncrement(unary, index);
            return;
        }

        // Unsupported target: evaluate the operand so the stack stays balanced.
        GenerateExpression(unary.Operand);
    }

    // A member is writable through LoadField/StoreField when it is a field
    // (static or not) or a property without getter or setter that is not
    // static. Properties with a getter and a setter take the accessor path,
    // other accessor properties are rejected by the binder; a static property without accessors has no assigned path
    // (the static path applies only to FieldSymbol) and falls through to
    // the unsupported-target fallback below.
    private static bool IsWritableFieldMember(Symbol member) => member switch
    {
        FieldSymbol => true,
        PropertySymbol prop => !prop.HasGetter && !prop.HasSetter && !prop.IsStatic,
        _ => false
    };

    // Same opcode selection as the local/parameter path: int64 -> I64,
    // float64/number/float32 -> F64, everything else (including decimal,
    // bigint, uint32, uint64, int16, any) -> I32.
    private static Instruction AddStep(Opcode op) => op switch
    {
        DynNumericIR.StepAdd => new Instruction(DynNumericIR.Binary, (int)DynBinaryKind.StepAdd),
        DynNumericIR.StepSub => new Instruction(DynNumericIR.Binary, (int)DynBinaryKind.StepSub),
        _ => new Instruction(op)
    };

    private static Opcode IncrementAddOp(TsType operandType, TokenKind op)
    {
        if (operandType is TsAnyType || GetRuntimeType(operandType) == TsType.BigInt)
            return op == TokenKind.PlusPlus ? DynNumericIR.StepAdd : DynNumericIR.StepSub;
        return IncrementAddOpCore(operandType, op);
    }

    private static Opcode IncrementAddOpCore(TsType operandType, TokenKind op)
    {
        bool isInt64 = operandType == TsType.Int64;
        bool isFloat = operandType == TsType.Float64 || operandType == TsType.Number || operandType == TsType.Float32;
        return op == TokenKind.PlusPlus
            ? (isInt64 ? Opcode.Add_I64 : isFloat ? Opcode.Add_F64 : Opcode.Add_I32)
            : (isInt64 ? Opcode.Sub_I64 : isFloat ? Opcode.Sub_F64 : Opcode.Sub_I32);
    }

    private void GenerateMemberIncrement(BoundUnaryExpression unary, BoundMemberAccessExpression member)
    {
        var operandType = unary.Operand.Type;
        bool isInt64 = operandType == TsType.Int64;
        bool isFloat = operandType == TsType.Float64 || operandType == TsType.Number || operandType == TsType.Float32;
        var addOp = IncrementAddOp(operandType, unary.Operator);

        if (member.Member is FieldSymbol { IsStatic: true } staticField)
        {
            string globalName = staticField.RuntimeName ?? $"$static:{staticField.Name}";
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadGlobal, 0, 0, globalName));
            if (unary.IsPrefix)
            {
                EmitConstOne(isInt64, isFloat);
                _currentBlock!.Instructions.Add(AddStep(addOp));
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            }
            else
            {
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                EmitConstOne(isInt64, isFloat);
                _currentBlock!.Instructions.Add(AddStep(addOp));
            }
            _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0, globalName));
            return;
        }

        string fieldName = GetRuntimeFieldName(member.Member);
        int tmpObj = _tempCounter++;
        int tmpVal = _tempCounter++;

        GenerateExpression(member.Object);
        EmitStoreLocal(tmpObj);
        EmitLoadLocal(tmpObj);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, fieldName));
        if (unary.IsPrefix)
        {
            EmitConstOne(isInt64, isFloat);
            _currentBlock!.Instructions.Add(AddStep(addOp));
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        }
        else
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            EmitConstOne(isInt64, isFloat);
            _currentBlock!.Instructions.Add(AddStep(addOp));
        }
        EmitStoreLocal(tmpVal);
        EmitLoadLocal(tmpObj);
        EmitLoadLocal(tmpVal);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, fieldName));
    }

    private void GenerateIndexIncrement(BoundUnaryExpression unary, BoundIndexExpression index)
    {
        var operandType = unary.Operand.Type;
        bool isInt64 = operandType == TsType.Int64;
        bool isFloat = operandType == TsType.Float64 || operandType == TsType.Number || operandType == TsType.Float32;
        var addOp = IncrementAddOp(operandType, unary.Operator);

        int tmpObj = _tempCounter++;
        int tmpIdx = _tempCounter++;
        int tmpVal = _tempCounter++;

        GenerateExpression(index.Object);
        EmitStoreLocal(tmpObj);
        GenerateExpression(index.Index);
        EmitStoreLocal(tmpIdx);
        EmitLoadLocal(tmpObj);
        EmitLoadLocal(tmpIdx);
        EmitLoadIndex(index.IsMapStorage, IsEligibleErasedMapIndex(index.Object.Type, index.Index));
        if (unary.IsPrefix)
        {
            EmitConstOne(isInt64, isFloat);
            _currentBlock!.Instructions.Add(AddStep(addOp));
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        }
        else
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            EmitConstOne(isInt64, isFloat);
            _currentBlock!.Instructions.Add(AddStep(addOp));
        }
        EmitStoreLocal(tmpVal);
        EmitLoadLocal(tmpObj);
        EmitLoadLocal(tmpIdx);
        EmitLoadLocal(tmpVal);
        EmitStoreIndex(index.IsMapStorage, IsEligibleErasedMapIndex(index.Object.Type, index.Index));
    }

    private void GenerateBoxedIncrement(BoundUnaryExpression unary, Symbol symbol)
    {
        int boxSlot = GetBoxSlot(symbol);
        var slotType = symbol.Type;
        bool isInt64 = slotType == TsType.Int64;
        bool isFloat = slotType == TsType.Float64 || slotType == TsType.Number || slotType == TsType.Float32;
        var addOp = IncrementAddOp(slotType, unary.Operator);

        if (!unary.IsPrefix)
        {
            // old value first: box.v
            EmitLoadLocal(boxSlot);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, "v"));
        }

        EmitLoadLocal(boxSlot);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, "v"));
        EmitConstOne(isInt64, isFloat);
        _currentBlock.Instructions.Add(AddStep(addOp));
        _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));

        if (unary.IsPrefix)
        {
            EmitLoadLocal(boxSlot);
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, "v"));
        }
    }

    private void EmitConstOne(bool isInt64, bool isFloat = false)
    {
        if (isInt64)
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_I64, 0, 0, 1L));
        else if (isFloat)
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_F64, 0, 0, 1.0));
        else
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_I32, 1));
    }

    private void GenerateTaggedCall(BoundCallExpression call)
    {
        if (call.Callee is BoundMemberAccessExpression
            {
                IsNullConditional: false,
                Member: MethodSymbol { IsStatic: false, HasManagedBody: true, DeclaringClassName: { } owner } method
            } access)
        {
            string target = $"{owner}::{method.RuntimeName ?? method.Name}";
            GenerateExpression(access.Object);
            var start = _currentBlock!;
            var check = new Instruction(Opcode.CheckTemplateReceiver, 0, 0, target);
            start.Instructions.Add(check);
            foreach (var argument in call.Arguments) GenerateExpression(argument);
            var tail = new Instruction(Opcode.CallTemplateMethod, 0, call.Arguments.Count + 1, target);
            _currentBlock!.Instructions.Add(tail);
            if (!call.IsNullConditional && access.TypedDotDeclaration is { Getter: false } dot)
                _dotSites.Add((start, check, 1, _currentBlock, tail, dot, call.Arguments.Count));
            return;
        }

        if (call.TaggedReference is { IsActive: true } reference)
        {
            var resolve = new Instruction(TaggedIROpcodes.ResolveTemplateReference, reference.Index == null ? 0 : 1);
            if (call.Callee is BoundIndexExpression { IsNullConditional: false, IsMapStorage: false } indexed &&
                IsEligibleErasedMapIndex(indexed.Object.Type, indexed.Index))
            {
                GenerateTaggedErasedMapResolution(reference.Receiver, indexed.Index, resolve);
            }
            else
            {
                GenerateExpression(reference.Receiver);
                if (reference.Index is { } key) GenerateExpression(key);
                else _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, reference.Name!));
                _currentBlock!.Instructions.Add(resolve);
            }
            _taggedReferences.Add((resolve, reference));
            foreach (var argument in call.Arguments) GenerateExpression(argument);
            _currentBlock!.Instructions.Add(new Instruction(TaggedIROpcodes.CallTemplateReference, call.Arguments.Count));
            return;
        }

        BasicBlock? dotStart = null;
        Instruction? dotFirst = null;
        int dotWidth = 0;
        switch (call.Callee)
        {
            case BoundMemberAccessExpression
            {
                IsNullConditional: false,
                Member: FieldSymbol { IsStatic: false } or PropertySymbol { IsStatic: false }
            } member:
            {
                int slot = _tempCounter++;
                GenerateExpression(member.Object);
                var start = _currentBlock!;
                var check = new Instruction(Opcode.CheckTemplateReceiver);
                start.Instructions.Add(check);
                int at = start.Instructions.Count - 1;
                EmitStoreLocal(slot);
                GenerateMemberAccess(member, slot);
                if (!call.IsNullConditional && member.TypedDotDeclaration is { Getter: true })
                {
                    dotStart = start;
                    dotFirst = check;
                    dotWidth = start.Instructions.Count - at;
                }
                break;
            }
            case BoundIndexExpression { IsNullConditional: false } index:
            {
                // Computing the key expression is part of resolving the tag
                // reference, before either the nullish failure or substitutions.
                int receiver = _tempCounter++, key = _tempCounter++;
                GenerateExpression(index.Object); EmitStoreLocal(receiver);
                GenerateExpression(index.Index); EmitStoreLocal(key);
                EmitLoadLocal(receiver);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.CheckTemplateReceiver));
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
                GenerateIndex(index, receiver, key);
                break;
            }
            default: GenerateExpression(call.Callee); break;
        }
        foreach (var argument in call.Arguments) GenerateExpression(argument);
        var valueTail = new Instruction(Opcode.CallTemplateValue, call.Arguments.Count);
        _currentBlock!.Instructions.Add(valueTail);
        if (dotStart != null)
            _dotSites.Add((dotStart, dotFirst!, dotWidth, _currentBlock, valueTail,
                ((BoundMemberAccessExpression)call.Callee).TypedDotDeclaration!, call.Arguments.Count));
    }

    private void GenerateTaggedErasedMapResolution(BoundNode baseExpression, BoundNode keyExpression, Instruction fallbackRead)
    {
        int receiver = _tempCounter++, key = _tempCounter++;
        GenerateExpression(baseExpression); EmitStoreLocal(receiver);
        GenerateExpression(keyExpression); EmitStoreLocal(key);
        EmitLoadLocal(receiver);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.CheckTemplateReceiver));
        EmitLoadLocal(key);
        EmitMapOperation(MapSelectorTest, 2); // consumes the checked base and raw key

        var function = _currentFunction!;
        var property = function.CreateBlock();
        var fallback = function.CreateBlock();
        var join = function.CreateBlock();
        EmitBranchTrue(property.Id);
        EmitBranch(fallback.Id);

        _currentBlock = property;
        EmitLoadLocal(receiver); // keep the original base below the read operands
        EmitLoadLocal(receiver);
        EmitLoadLocal(key);
        EmitMapOperation(MapReadMember, 2);
        EmitBranch(join.Id);

        _currentBlock = fallback;
        EmitLoadLocal(receiver);
        EmitLoadLocal(key);
        _currentBlock.Instructions.Add(fallbackRead);
        EmitBranch(join.Id);

        _currentBlock = join; // [captured base, selected]; next comes the template
    }

    private void GenerateCallBody(BoundCallExpression call)
    {
        if (call.OrdinaryErrorConstruction != null)
            throw new InvalidOperationException("Ordinary Error subclass super must be a direct statement");
        if (call.IsImmediateNativePromiseResolve)
        {
            foreach (var argument in call.Arguments) GenerateExpression(argument);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, call.Arguments.Count, PromiseResolveOperand.DirectCall));
            return;
        }

        if (call.IsNativeTextEncode)
        {
            GenerateExpression(((BoundMemberAccessExpression)call.Callee).Object);
            foreach (var argument in call.Arguments) GenerateExpression(argument);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, call.Arguments.Count + 1, TextEncoderOperand.Encode));
            return;
        }

        if (call.IsTagged)
        {
            GenerateTaggedCall(call);
            return;
        }

        if (call.Callee is BoundMemberAccessExpression { Object: BoundSuperExpression { Target: { } target } super })
        {
            GenerateSuperMethodCall(call, super, target);
            return;
        }

        // RT-97: no value stands for a base constructor, so a spread `super(...)` is a call by operand.
        if (call.Callee is BoundSuperExpression spreadSuper && call.Arguments.Any(argument => argument is BoundSpreadExpression))
        {
            EmitSuperReceiver(spreadSuper);
            GenerateArgumentArray(call.Arguments);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 2,
                MethodOperand.SpreadSuper(SuperConstructorTarget(spreadSuper))));
            return;
        }

        if (call.Callee is BoundMemberAccessExpression member &&
            (IsNativeMapMember(member) || (IsErasedMapReceiver(member.Object.Type) &&
                IsMapSelector(member.Member.Name))))
        {
            GenerateMapCall(call, member.Object,
                member.IsNullConditional, member.Member.Name, null, IsNativeMapMember(member));
            return;
        }

        if (call.Callee is BoundIndexExpression { IsMapStorage: false } index &&
            IsEligibleErasedMapIndex(index.Object.Type, index.Index))
        {
            GenerateMapCall(call, index.Object, index.IsNullConditional, null, index.Index, false);
            return;
        }

        GenerateCallCore(call);
    }

    // Split only native Map from the exact pre-existing generic call route.
    // The fallback still uses its former dispatch helper and positional ABI.
    private void GenerateMapCall(BoundCallExpression call, BoundNode receiver,
        bool optionalReceiver, string? field, BoundNode? key, bool typed)
    {
        int receiverSlot = _tempCounter++;
        GenerateExpression(receiver);
        EmitStoreLocal(receiverSlot);

        var fn = _currentFunction!;
        var finish = fn.CreateBlock();

        // Receiver optionality is a syntax gate before even a nominal
        // probe: an erased nullish receiver cannot carry a native brand.
        if (optionalReceiver)
        {
            EmitLoadLocal(receiverSlot);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NullCheck));
            var skip = fn.CreateBlock();
            var actual = fn.CreateBlock();
            EmitBranchTrue(skip.Id);
            EmitBranch(actual.Id);
            _currentBlock = skip;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            EmitBranch(finish.Id);
            _currentBlock = actual;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        }

        if (!typed)
        {
            // A live non-Map receiver still takes its existing call path.
            // Pass the capture only: the former branch still controls key evaluation.
            EmitLoadLocal(receiverSlot);
            EmitMapOperation(MapReceiverTest, 1);
            var map = fn.CreateBlock();
            var fallback = fn.CreateBlock();
            EmitBranchTrue(map.Id);
            EmitBranch(fallback.Id);
            _currentBlock = fallback;
            GenerateCallCore(call, receiverSlot);
            EmitBranch(finish.Id);
            _currentBlock = map;
        }

        int? keySlot = null;
        if (key is not null)
        {
            keySlot = _tempCounter++;
            GenerateExpression(key);
            EmitStoreLocal(keySlot.Value);
            EmitLoadLocal(receiverSlot);
            EmitLoadLocal(keySlot.Value);
            EmitMapOperation(MapSelectorTest, 2);
            var member = fn.CreateBlock();
            var raw = fn.CreateBlock();
            EmitBranchTrue(member.Id);
            EmitBranch(raw.Id);
            _currentBlock = raw;
            GenerateCallCore(call, receiverSlot, keySlot);
            EmitBranch(finish.Id);
            _currentBlock = member;
        }

        EmitLoadLocal(receiverSlot); // receiver channel
        EmitLoadLocal(receiverSlot); // property lookup
        if (keySlot is int classifiedKey)
        {
            EmitLoadLocal(classifiedKey);
            EmitMapOperation(MapReadMember, 2);
        }
        else
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, field!));
        }
        GenerateSelectedMemberInvocation(call, InvokeMapMemberReference);
        EmitBranch(finish.Id);
        _currentBlock = finish;
    }

    private void GenerateCallCallee(BoundNode callee, int? receiverSlot, int? keySlot)
    {
        if (receiverSlot is null)
            GenerateExpression(callee);
        else if (callee is BoundIndexExpression index)
            GenerateIndex(index, receiverSlot, keySlot, allowMapDispatch: false);
        else
            GenerateMemberAccess((BoundMemberAccessExpression)callee, receiverSlot);
    }

    private void GenerateCallCore(BoundCallExpression call, int? receiverSlot = null, int? keySlot = null,
        bool testedBox = false, bool testedDate = false, bool testedWellFormed = false, bool testedBigInt = false)
    {
        if (!testedBox && GetStringBoxCallReceiver(call.Callee) is { } boxed)
        {
            if (IsStringBoxReceiver(boxed.Type))
                GenerateStringBoxCall(call, boxed, receiverSlot, keySlot);
            else
                GenerateErasedStringBoxCall(call, boxed, receiverSlot, keySlot);
            return;
        }

        if (!testedDate && GetDateIntrinsicReceiver(call.Callee) is { } date)
        {
            GenerateDateIntrinsicCall(call, date, receiverSlot, keySlot);
            return;
        }

        if (!testedWellFormed && GetErasedWellFormedReferenceReceiver(call) is { } erasedString)
        {
            GenerateErasedWellFormedCall(call, erasedString, receiverSlot, keySlot);
            return;
        }

        if (!testedBigInt && call.Callee is BoundMemberAccessExpression bigIntMember &&
            BigIntValueOperand.IsSelector(bigIntMember.Member.Name) &&
            (bigIntMember.IsNativeBigIntStatic || IsErasedMapReceiver(bigIntMember.Object.Type) ||
             bigIntMember.Object.Type is TsTypeParameter))
        {
            GenerateBigIntMemberCall(call, bigIntMember, receiverSlot, keySlot);
            return;
        }

        bool hasSpread = call.Arguments.Any(arg => arg is BoundSpreadExpression);
        if (!call.IsNullConditional && call.Callee is BoundMemberAccessExpression { IsNullConditional: true } optionalSet
            && IsNativeSetMember(optionalSet))
        {
            GenerateOptionalSetReceiverCall(call, optionalSet, hasSpread);
            return;
        }
        if (!(_currentFunction!.IsGenerator && _currentFunction.IsAsync) &&
            GetGeneratorReferenceTarget(call, hasSpread) is { } generatorReferenceTarget)
        {
            GenerateMemberReferenceCall(call, generatorReferenceTarget, helper: null, capturedReceiver: receiverSlot, capturedKey: keySlot);
            return;
        }
        if (GetSetReferenceTarget(call, hasSpread) is { } setReferenceTarget)
        {
            GenerateMemberReferenceCall(call, setReferenceTarget, capturedReceiver: receiverSlot, capturedKey: keySlot);
            return;
        }
        if (GetRegexReferenceTarget(call, hasSpread) is { } regexReferenceTarget)
        {
            GenerateMemberReferenceCall(call, regexReferenceTarget, InvokeRegexMemberReference, capturedReceiver: receiverSlot, capturedKey: keySlot);
            return;
        }
        if (call.Callee is BoundMemberAccessExpression { IsNullConditional: true } optionalString
            && IsStringMemberCandidate(optionalString) && !call.IsNullConditional && !hasSpread)
        {
            GenerateOptionalStringDotCall(call, optionalString, receiverSlot);
            return;
        }
        if (GetStringReferenceTarget(call, hasSpread) is { } stringReferenceTarget)
        {
            GenerateMemberReferenceCall(call, stringReferenceTarget, InvokeStringMemberReference,
                guardStringReceiver: call.Callee switch
                {
                    BoundMemberAccessExpression member => member.IsNullConditional,
                    BoundIndexExpression index => index.IsNullConditional,
                    _ => false,
                }, capturedReceiver: receiverSlot, capturedKey: keySlot);
            return;
        }
        // RT-97: a method read for `?.()` or for a spread call still runs on its receiver.
        if ((call.IsNullConditional || hasSpread) && call.Callee is BoundMemberAccessExpression applied && IsAppliedMember(applied))
        {
            GenerateMethodApply(call, applied, receiverSlot, hasSpread);
            return;
        }
        // RT-97: as is `x["m"](...)`, written with any of those, when `m` names a method.
        if (call.Callee is BoundIndexExpression element && NamesMethod(element))
        {
            GenerateElementApply(call, element, receiverSlot, keySlot, hasSpread);
            return;
        }
        // RT-97: a call written over `x.h!` or `(x.h as F)` reads the member on `x` like `x.h()`.
        if (AssertedMember(call.Callee) is { } asserted)
        {
            GenerateMethodApply(call, asserted, receiverSlot, hasSpread);
            return;
        }
        if (call.IsNullConditional)
        {
            GenerateOptionalCall(call, receiverSlot, keySlot);
            return;
        }
        if (hasSpread)
        {
            if (call.PacksArrayFromSpread)
            {
                GenerateArgumentArray(call.Arguments);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 1, "Array::<from-spread>"));
            }
            else
            {
                GenerateSpreadCall(call, receiverSlot, keySlot);
            }
            return;
        }
        if (call.Callee is BoundMemberAccessExpression { IsNativeStringFactory: true } or
            BoundMemberAccessExpression { NativeDateStatic: not DateStaticSelector.None })
        {
            GenerateCallCallee(call.Callee, receiverSlot, keySlot);
            foreach (var argument in call.Arguments)
                GenerateExpression(argument);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.CallDynamic, call.Arguments.Count));
            return;
        }
        if (call.Callee is BoundMemberAccessExpression memberAccess)
        {
            if (memberAccess.IsNativeDateMutator || memberAccess.IsNativeDateLocalReader)
            {
                // A nongenuine receiver reaching a statically typed native
                // site still takes ordinary member resolution, never an
                // intrinsic or a receiver-first Date::setX name by spelling.
                GenerateExpressionOrLoadCaptured(memberAccess.Object, receiverSlot);
                foreach (var argument in call.Arguments)
                    GenerateExpression(argument);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.CallVirt, 0, call.Arguments.Count + 1,
                    memberAccess.IsNativeDateLocalReader ? DateMemberOperand.LateRead(memberAccess.Member.Name) : memberAccess.Member.Name));
                return;
            }

            if (memberAccess.Member is MethodSymbol { DeclaringClassName: null } structuralMethod)
            {
                GenerateExpressionOrLoadCaptured(memberAccess.Object, receiverSlot);
                for (int i = 0; i < call.Arguments.Count; i++)
                    GenerateExpression(call.Arguments[i]);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.CallVirt, 0, call.Arguments.Count + 1, structuralMethod.Name));
                return;
            }

            if (memberAccess.Member is not MethodSymbol)
            {
                // AG: una variable local con `ClassValue` también accede por
                // la puerta estática, como un `ClassSymbol`.
                if ((memberAccess.Object is BoundVariableExpression { Symbol: ClassSymbol }
                        || memberAccess.Object is BoundVariableExpression { Symbol: LocalSymbol { ClassValue: not null } })
                    && memberAccess.Member is (FieldSymbol { IsStatic: true } or PropertySymbol { IsStatic: true, HasGetter: true }))
                {
                    // Ciclo 10 (W, W-9): el miembro estático guarda un
                    // callable y no hay objeto receptor: se carga el valor
                    // del miembro (LoadGlobal para campos, Call al getter
                    // para propiedades) y se despacha dinámicamente.
                    GenerateMemberAccess(memberAccess);
                    for (int i = 0; i < call.Arguments.Count; i++)
                        GenerateExpression(call.Arguments[i]);
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.CallDynamic, call.Arguments.Count));
                    return;
                }
                GenerateExpressionOrLoadCaptured(memberAccess.Object, receiverSlot);
                for (int i = 0; i < call.Arguments.Count; i++)
                    GenerateExpression(call.Arguments[i]);
                string selector = memberAccess.Member.Name;
                _currentBlock!.Instructions.Add(new Instruction(Opcode.CallVirt, 0, call.Arguments.Count + 1,
                    IsErasedDateReceiver(memberAccess.Object.Type) && DateMemberOperand.IsLocalSelector(selector)
                        ? DateMemberOperand.LateRead(selector) : selector));
                return;
            }

            // Static namespace calls (Math.floor, console.log) have no
            // receiver value: skip the object load and pass args only.
            // Ciclo 9 (V, opción (b), §2.2): un método estático de usuario se
            // genera con un parámetro fantasma `this` en el slot 0, así que
            // se emite un receptor ficticio `Void` cuando el método tiene
            // parámetros explícitos, para que los argumentos caigan en sus
            // slots. Solo se emite cuando hay parámetros que proteger: los
            // builtins de espacio de nombres (Math, Array, JSON, ...) tienen
            // listas de parámetros vacías y leerían el ficticio como primer
            // argumento. Un estático de usuario sin parámetros tampoco lo
            // necesita: su slot 0 ya es `Void` por inicialización del frame.
            // AG: una variable local con `ClassValue` también accede por la
            // puerta estática, como un `ClassSymbol`.
            bool isStatic = memberAccess.Object is BoundVariableExpression { Symbol: ClassSymbol }
                || memberAccess.Object is BoundVariableExpression { Symbol: LocalSymbol { ClassValue: not null } };
            bool emitDummyReceiver = isStatic
                && memberAccess.Member is MethodSymbol staticMethodSym
                && staticMethodSym.Parameters.Count > 0;
            if (!isStatic)
            {
                GenerateExpressionOrLoadCaptured(memberAccess.Object, receiverSlot);
                // Before the arguments, so the TypeError is raised before they are evaluated (as in JavaScript).
                if (!memberAccess.IsNullConditional && NeedsReceiverGuard(memberAccess.Object))
                    _currentBlock!.Instructions.Add(new Instruction(NullishReceiverIROpcodes.Check, 0, 0, memberAccess.Member.Name));
            }
            else if (emitDummyReceiver)
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            for (int i = 0; i < call.Arguments.Count; i++)
                GenerateExpression(call.Arguments[i]);

            // RT-97: no function bears the name of an abstract or body-less optional method, so the
            // runtime picks one from the receiver. A bare CallVirt would let an older runtime run
            // whatever its site resolved first; this operand it rejects.
            if (memberAccess.Member is MethodSymbol { HasNoBody: true, DeclaringClassName: { } declarer } bodyless)
            {
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 1 + call.Arguments.Count,
                    MethodOperand.Virtual($"{declarer}::{bodyless.Name}")));
                return;
            }

            string funcName = "";
            // AG: el nombre de la clase sale del símbolo que corresponda
            // (`ClassSymbol` o el `ClassValue` de la variable local).
            string className = isStatic
                ? memberAccess.Object switch
                {
                    BoundVariableExpression { Symbol: ClassSymbol cs } => cs.Name,
                    BoundVariableExpression { Symbol: LocalSymbol { ClassValue: { } cv } } => cv.Name,
                    _ => GetClassName(memberAccess.Object.Type)
                }
                : GetClassName(memberAccess.Object.Type);

            if (memberAccess.Member is MethodSymbol methodSym)
                funcName = BoundWellFormedTarget(memberAccess) ??
                    $"{methodSym.DeclaringClassName ?? className}::{methodSym.RuntimeName ?? methodSym.Name}";
            else if (memberAccess.Member is PropertySymbol propSym)
                funcName = $"{className}::{propSym.Name}";

            int totalArgs = (!isStatic || emitDummyReceiver ? 1 : 0) + call.Arguments.Count;
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, totalArgs, funcName)
            {
                NumberSite = isStatic && !emitDummyReceiver ? call.NativeNumberOrigin switch
                {
                    NumberOrigin.ParseInt => NumberSiteKind.ParseInt,
                    NumberOrigin.ParseFloat => NumberSiteKind.ParseFloat,
                    _ => NumberSiteKind.None
                } : NumberSiteKind.None
            });
        }
        else if (call.Callee is BoundSuperExpression superExpr)
        {
            EmitSuperReceiver(superExpr);
            for (int i = 0; i < call.Arguments.Count; i++)
                GenerateExpression(call.Arguments[i]);

            int totalArgs = 1 + call.Arguments.Count;
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, totalArgs, SuperConstructorTarget(superExpr)));
        }
        else if (call.Callee is BoundVariableExpression { Symbol: FunctionSymbol funcSym })
        {
            var target = funcSym.EmitName;
            if (_capturesByFunction.TryGetValue(target, out var calleeCaptures))
            {
                // Direct call to a capturing function: build its closure from
                // the boxes visible here, then dispatch dynamically.
                EmitClosureCreation(target, calleeCaptures);
                for (int i = 0; i < call.Arguments.Count; i++)
                    GenerateExpression(call.Arguments[i]);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.CallDynamic, call.Arguments.Count));
                return;
            }

            for (int i = 0; i < call.Arguments.Count; i++)
                GenerateExpression(call.Arguments[i]);

            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, call.Arguments.Count, target)
            {
                IsDirectNativeBigInt = call.Callee is BoundVariableExpression { IsNativeBigIntRoot: true },
                IsDirectNativeString = call.IsDirectNativeString,
                NumberSite = call.NativeNumberOrigin == NumberOrigin.CallNumber
                    ? NumberSiteKind.CallNumber : NumberSiteKind.None
            });
        }
        else
        {
            // Function-typed value (callback parameter, local, lambda result):
            // push the callee value, then args, and dispatch dynamically.
            GenerateCallCallee(call.Callee, receiverSlot, keySlot);
            for (int i = 0; i < call.Arguments.Count; i++)
                GenerateExpression(call.Arguments[i]);

            _currentBlock!.Instructions.Add(new Instruction(Opcode.CallDynamic, call.Arguments.Count));
        }
    }

    // super(message, options) on the builtin Error family: no script constructor exists.
    private static string SuperConstructorTarget(BoundSuperExpression super) =>
        super.BaseClass.IsBuiltinError ? ErrorInitOperand : $"{super.BaseClass.Name}::.ctor";

    // RT-97: `super.m(...)` never depends on the receiver's class. The runtime looks for the method
    // from the lexical base class; where it cannot follow that chain by name, the operand names the
    // declaring function.
    private void GenerateSuperMethodCall(BoundCallExpression call, BoundSuperExpression super, SuperCallTarget target)
    {
        // A compilation reports this before; a module compiled alone has only this check.
        if (_classNames.SuperProblem(target) is { } problem)
            throw new InvalidOperationException($"'super.{target.Method}' cannot be resolved: {problem}");
        EmitSuperReceiver(super);
        bool spread = call.Arguments.Any(argument => argument is BoundSpreadExpression);
        if (spread)
            GenerateArgumentArray(call.Arguments);
        else
            foreach (var argument in call.Arguments)
                GenerateExpression(argument);
        bool walk = !target.Base.IsBuiltinError && _classNames.CanWalk(target.Base, target.Declarer);
        char find = walk ? MethodOperand.SuperWalk
            : target.Declarer.IsBuiltinError ? MethodOperand.SuperErrorText : MethodOperand.SuperExact;
        var start = walk ? target.Base : target.Declarer;
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 1 + (spread ? 1 : call.Arguments.Count),
            MethodOperand.Super(find, spread, $"{start.Name}::{target.Method}")));
    }

    private const string MapReceiverTest = "Map::<is-receiver>";
    private const string MapSelectorTest = "Map::<is-erased-member>";
    private const string MapReadMember = "Map::<read-erased-member>";
    private const string MapWriteMember = "Map::<write-erased-member>";
    private const string MapDeleteMember = "Map::<delete-erased-member>";
    private const string InvokeMapMemberReference = "Map::<invoke-member-reference>";

    private static bool IsMapSelector(string name) => name is
        "set" or "get" or "has" or "delete" or "clear" or "keys" or "values" or "entries" or "forEach";

    private static bool IsNativeMapMember(BoundMemberAccessExpression member)
    {
        var type = member.Object.Type;
        while (type is TsNullableType nullable) type = nullable.ElementType;
        return (type is TsMapType || (member.IsNullConditional && type is TsUnionType union &&
                union.Types.Count(t => t is not (TsNullType or TsUndefinedType)) == 1 &&
                union.Types.Any(t => t is TsMapType))) &&
            member.Member is MethodSymbol { DeclaringClassName: "Map", IsStatic: false } symbol &&
            IsMapSelector(symbol.Name);
    }

    private static bool IsErasedMapReceiver(TsType type)
    {
        while (type is TsNullableType nullable) type = nullable.ElementType;
        return type is TsAnyType;
    }

    private static bool IsEligibleErasedMapIndex(TsType receiver, BoundNode key)
    {
        if (!IsErasedMapReceiver(receiver)) return false;
        if (key is not BoundLiteralExpression { Type: TsLiteralType literalType } literal)
            return true;

        // Follow GenerateLiteral's actual emitted carriers. Only the already
        // bound literal is visible here; do not unwrap surviving casts, infer
        // values from initializers, or convert anything to a string.
        var type = literalType.BaseType;
        if (type is TsPrimitiveType { Name: "string" } && literal.Value is string name)
            return IsMapSelector(name);
        if (type is TsPrimitiveType { IsNumericType: true } &&
            literal.Value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal)
            return false;
        return true;
    }

    private void EmitMapOperation(string selector, int arity) =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, arity, selector));

    // Existing qualified Call with [receiver, property value, positional array].
    // The spelling cannot be defined by TypeScript source or linked as a user function.
    private const string InvokeStringMemberReference = "String::<invoke-member-reference>";
    private const string InvokeSetMemberReference = "Set::<invoke-member-reference>";
    private const string InvokeRegexMemberReference = "RegExp::<invoke-member-reference>";
    private const string ReadTypedRegexTestReference = "RegExp::<typed-test-reference>";

    private static bool IsNativeSetMethodName(string name) => name is
        "add" or "has" or "delete" or "clear" or "keys" or "values" or "entries" or "forEach";

    private static bool IsNativeSetReceiver(TsType type)
    {
        while (type is TsNullableType nullable)
            type = nullable.ElementType;
        return type is TsSetType || (type is TsUnionType union
            && union.Types.Count(t => t is not (TsNullType or TsUndefinedType)) == 1
            && union.Types.Any(t => t is TsSetType));
    }

    private static bool IsNativeSetMember(BoundMemberAccessExpression member) =>
        member.Member is MethodSymbol { DeclaringClassName: "Set" } method
        && IsNativeSetReceiver(member.Object.Type) && IsNativeSetMethodName(method.Name);

    private static bool IsGeneratorSelector(string name) => name is "next" or "return" or "throw";

    private static BoundNode? GetGeneratorReferenceTarget(BoundCallExpression call, bool hasSpread) => call.Callee switch
    {
        BoundMemberAccessExpression { IsNullConditional: false } member
            when (hasSpread || call.IsNullConditional) && member.Object.Type is TsAnyType &&
                IsGeneratorSelector(member.Member.Name) => member.Object,
        BoundIndexExpression { IsMapStorage: false, IsNullConditional: false, Index: BoundLiteralExpression { Value: string name } } index
            when index.Object.Type is TsAnyType && IsGeneratorSelector(name) => index.Object,
        _ => null
    };

    private static BoundNode? GetSetReferenceTarget(BoundCallExpression call, bool hasSpread)
    {
        if (call.Callee is BoundIndexExpression { IsMapStorage: false, IsNullConditional: false } index
            && (index.Object.Type is TsAnyType || IsNativeSetReceiver(index.Object.Type)))
        {
            // Known unrelated literals keep the original CallDynamic route.
            // Only an evaluated key can need the runtime reference check.
            if (index.Index is not BoundLiteralExpression literal ||
                (literal.Value is string name && IsNativeSetMethodName(name)))
                return index.Object;
        }
        if ((hasSpread || call.IsNullConditional) && call.Callee is BoundMemberAccessExpression member
            && (IsNativeSetMember(member) ||
                (member.Object.Type is TsAnyType && IsNativeSetMethodName(member.Member.Name))))
            return member.Object;
        return null;
    }

    private static bool IsRegexInterface(TsType type) =>
        type is TsInterfaceType { Name: "RegExp", IsStructural: true } shape &&
        shape.Properties.TryGetValue("lastIndex", out var cursor) && !cursor.IsReadonly &&
        cursor.Type.Equals(TsType.Number) &&
        shape.Methods.TryGetValue("test", out var test) && test.ReturnType.Equals(TsType.Bool) &&
        test.Parameters.Count == 1 &&
        (test.Parameters[0].Type is TsAnyType or TsUnknownType or TsNullableType { ElementType: TsUnknownType });

    private static bool IsStructuralRegexTest(BoundMemberAccessExpression access) =>
        access.Member is MethodSymbol { Name: "test", DeclaringClassName: null } && IsRegexInterface(access.Object.Type);

    private static bool IsStructuralRegexExec(TsType type)
    {
        if (!IsRegexInterface(type) || type is not TsInterfaceType shape ||
            !shape.Methods.TryGetValue("exec", out var exec) || exec.IsStatic ||
            exec.Parameters.Count != 1 || exec.Parameters[0].IsRest ||
            exec.Parameters[0].Type is not TsNullableType { ElementType: TsPrimitiveType { Name: "string" } } ||
            exec.ReturnType is not TsUnionType result || result.Types.Count != 2 ||
            !result.Types.Any(t => t is TsNullType))
            return false;
        if (result.Types.First(t => t is not TsNullType) is not
            TsInterfaceType { Name: "RegExpExecArray", IsStructural: true } array)
            return false;
        return HasReadonly("length", TsType.Number) && HasReadonly("index", TsType.Number) &&
            HasReadonly("input", TsType.String) && HasReadonly("groups", TsType.Undefined);

        bool HasReadonly(string name, TsType expected) => array.Properties.TryGetValue(name, out var slot) &&
            slot.IsReadonly && slot.Type.Equals(expected);
    }

    private static BoundNode? GetRegexReferenceTarget(BoundCallExpression call, bool hasSpread)
    {
        if (!hasSpread && !call.IsNullConditional &&
            call.Callee is BoundIndexExpression { IsMapStorage: false, IsNullConditional: false,
                Index: BoundLiteralExpression { Value: "exec" } } exec &&
            (exec.Object.Type is TsAnyType || IsStructuralRegexExec(exec.Object.Type)))
            return exec.Object;

        if (call.Callee is BoundIndexExpression { IsMapStorage: false } index &&
            (index.Object.Type is TsAnyType || IsRegexInterface(index.Object.Type)) &&
            (index.Index is not BoundLiteralExpression literal || literal.Value is "test"))
            return index.Object;

        if ((hasSpread || call.IsNullConditional) &&
            call.Callee is BoundMemberAccessExpression { Member.Name: "test" } member &&
            (member.Object.Type is TsAnyType || IsStructuralRegexTest(member)))
            return member.Object;

        return null;
    }

    private static bool IsStringMethodName(string name) => name is
        "charAt" or "charCodeAt" or "codePointAt" or "at" or "toUpperCase" or "toLowerCase" or
        "trim" or "trimStart" or "trimEnd" or "substring" or "slice" or "repeat" or "concat" or
        "includes" or "startsWith" or "endsWith" or "indexOf" or "lastIndexOf" or "replace" or
        "replaceAll" or "padStart" or "padEnd" or "split";

    private static bool IsStringReceiver(TsType type)
    {
        while (type is TsNullableType nullable) type = nullable.ElementType;
        return type is TsPrimitiveType { Name: "string" } ||
            (type is TsUnionType union &&
                union.Types.Any(t => t is TsPrimitiveType { Name: "string" }) &&
                union.Types.All(t => t is TsNullType or TsUndefinedType or TsPrimitiveType { Name: "string" }));
    }

    private static bool IsNativeDateReceiver(TsType type)
    {
        while (type is TsNullableType nullable) type = nullable.ElementType;
        return type is TsClassType { Name: "Date" } ||
            (type is TsUnionType union &&
                union.Types.Count(t => t is not (TsNullType or TsUndefinedType)) == 1 &&
                union.Types.Any(t => t is TsClassType { Name: "Date" }));
    }

    private static bool IsErasedDateReceiver(TsType type) => IsErasedMapReceiver(type) || type is TsTypeParameter;

    private static BoundNode? GetDateIntrinsicReceiver(BoundNode callee) => callee switch
    {
        BoundMemberAccessExpression member
            when member.IsNativeDateMutator || member.IsNativeDateLocalReader || IsErasedDateReceiver(member.Object.Type) => member.Object,
        BoundIndexExpression { IsMapStorage: false } index
            when IsNativeDateReceiver(index.Object.Type) || IsErasedDateReceiver(index.Object.Type) => index.Object,
        _ => null,
    };

    private void GenerateDateIntrinsicCall(BoundCallExpression call, BoundNode receiver, int? receiverSlot, int? keySlot)
    {
        int capture = receiverSlot ?? _tempCounter++;
        if (receiverSlot is null)
        {
            GenerateExpression(receiver);
            EmitStoreLocal(capture);
        }

        var function = _currentFunction!;
        var end = function.CreateBlock();
        bool optionalReceiver = call.Callee is BoundMemberAccessExpression { IsNullConditional: true } or
            BoundIndexExpression { IsNullConditional: true };
        if (optionalReceiver && call.Callee is BoundMemberAccessExpression member &&
            (member.IsNativeDateMutator || member.IsNativeDateLocalReader))
        {
            var skip = function.CreateBlock();
            var live = function.CreateBlock();
            EmitLoadLocal(capture);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NullCheck));
            EmitBranchTrue(skip.Id);
            EmitBranch(live.Id);
            _currentBlock = skip;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            EmitBranch(end.Id);
            _currentBlock = live;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        }

        string? field = null;
        if (call.Callee is BoundIndexExpression index)
        {
            if (keySlot is null)
            {
                keySlot = _tempCounter++;
                if (optionalReceiver)
                {
                    // Guard only key evaluation here. The ordinary fallback
                    // retains all of its previous optional-call behavior.
                    var skipKey = function.CreateBlock();
                    var evalKey = function.CreateBlock();
                    var keyReady = function.CreateBlock();
                    EmitLoadLocal(capture);
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.NullCheck));
                    EmitBranchTrue(skipKey.Id);
                    EmitBranch(evalKey.Id);
                    _currentBlock = skipKey;
                    _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
                    _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
                    EmitStoreLocal(keySlot.Value);
                    EmitBranch(keyReady.Id);
                    _currentBlock = evalKey;
                    _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
                    GenerateExpression(index.Index);
                    EmitStoreLocal(keySlot.Value);
                    EmitBranch(keyReady.Id);
                    _currentBlock = keyReady;
                }
                else
                {
                    GenerateExpression(index.Index);
                    EmitStoreLocal(keySlot.Value);
                }
            }
        }
        else
            field = GetRuntimeFieldName(((BoundMemberAccessExpression)call.Callee).Member);

        // A bare call on an ambiguous historical allocation remains late.
        // Only a historically value-selected shape may select a canonical
        // local reference early on that receiver.
        bool valueSelected = keySlot != null || call.IsNullConditional ||
            call.Arguments.Any(arg => arg is BoundSpreadExpression);
        EmitLoadLocal(capture);
        if (keySlot is int key) EmitLoadLocal(key);
        else _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, field!));
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 2,
            valueSelected ? DateMemberOperand.SelectValue : DateMemberOperand.SelectBare));
        var ordinary = function.CreateBlock();
        var selected = function.CreateBlock();
        EmitBranchTrue(selected.Id);
        EmitBranch(ordinary.Id);

        _currentBlock = selected;
        EmitLoadLocal(capture);
        EmitLoadLocal(capture);
        if (keySlot is int selectedKey)
        {
            EmitLoadLocal(selectedKey);
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadElement));
        }
        else
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, field!));
        GenerateSelectedMemberInvocation(call, DateMemberOperand.InvokeSelected);
        EmitBranch(end.Id);

        _currentBlock = ordinary;
        GenerateCallCore(call, capture, keySlot, testedBox: true, testedDate: true);
        EmitBranch(end.Id);
        _currentBlock = end;
    }

    private static bool IsStringBoxReceiver(TsType type)
    {
        while (type is TsNullableType nullable) type = nullable.ElementType;
        return type is TsStringBoxType || (type is TsUnionType union &&
            union.Types.Count(t => t is not (TsNullType or TsUndefinedType)) == 1 &&
            union.Types.Any(t => t is TsStringBoxType));
    }

    private static BoundNode? GetStringBoxCallReceiver(BoundNode callee)
    {
        BoundNode? receiver = callee switch
        {
            BoundMemberAccessExpression member => member.Object,
            BoundIndexExpression { IsMapStorage: false } index => index.Object,
            _ => null
        };
        return receiver != null && (IsStringBoxReceiver(receiver.Type) ||
            IsErasedMapReceiver(receiver.Type) || receiver.Type is TsTypeParameter) ? receiver : null;
    }

    private void GenerateStringBoxCall(BoundCallExpression call, BoundNode receiver, int? receiverSlot, int? keySlot) =>
        GenerateMemberReferenceCall(call, receiver, InvokeStringMemberReference,
            guardStringReceiver: call.Callee is BoundMemberAccessExpression { IsNullConditional: true } or
                BoundIndexExpression { IsNullConditional: true }, capturedReceiver: receiverSlot, capturedKey: keySlot, boxedString: true);

    private void GenerateErasedStringBoxCall(BoundCallExpression call, BoundNode receiver, int? receiverSlot, int? keySlot)
    {
        int capture = receiverSlot ?? _tempCounter++;
        if (receiverSlot is null)
        {
            GenerateExpression(receiver);
            EmitStoreLocal(capture);
        }

        var fn = _currentFunction!;
        var end = fn.CreateBlock();
        var branded = fn.CreateBlock();
        var ordinary = fn.CreateBlock();
        EmitLoadLocal(capture);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 1, StringValueOperand.IsBox));
        EmitBranchTrue(branded.Id);
        EmitBranch(ordinary.Id);
        _currentBlock = branded;
        GenerateStringBoxCall(call, receiver, capture, keySlot);
        EmitBranch(end.Id);
        _currentBlock = ordinary;
        GenerateCallCore(call, capture, keySlot, testedBox: true);
        EmitBranch(end.Id);
        _currentBlock = end;
    }

    private static bool IsStringLiteralReceiver(TsType type) =>
        type is TsLiteralType { BaseType: TsPrimitiveType { Name: "string" } };

    private static BoundNode? GetErasedWellFormedReferenceReceiver(BoundCallExpression call)
    {
        var receiver = call.Callee switch
        {
            BoundMemberAccessExpression member
                when StringValueOperand.WellFormedTarget(member.Member.Name) != null &&
                    (member.IsNullConditional || call.IsNullConditional || call.Arguments.Any(arg => arg is BoundSpreadExpression))
                => member.Object,
            BoundIndexExpression { IsMapStorage: false } index
                when index.Index is BoundLiteralExpression { Value: string selector } &&
                    StringValueOperand.WellFormedTarget(selector) != null ||
                    index.Index.Type is TsLiteralType { Value: string name } &&
                    StringValueOperand.WellFormedTarget(name) != null
                => index.Object,
            _ => null,
        };
        return receiver != null && (IsErasedMapReceiver(receiver.Type) || receiver.Type is TsTypeParameter)
            ? receiver : null;
    }

    private void GenerateErasedWellFormedCall(BoundCallExpression call, BoundNode receiver, int? receiverSlot, int? keySlot)
    {
        int capture = receiverSlot ?? _tempCounter++;
        if (receiverSlot is null)
        {
            GenerateExpression(receiver);
            EmitStoreLocal(capture);
        }

        // Public selector spelling alone cannot change an ordinary erased call.
        var fn = _currentFunction!;
        var selected = fn.CreateBlock();
        var ordinary = fn.CreateBlock();
        var end = fn.CreateBlock();
        EmitLoadLocal(capture);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.TypeOf));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, "string"));
        _currentBlock.Instructions.Add(new Instruction(Opcode.CmpStrictEq_Any));
        EmitBranchTrue(selected.Id);
        EmitBranch(ordinary.Id);
        _currentBlock = selected;
        GenerateMemberReferenceCall(call, receiver, InvokeStringMemberReference,
            capturedReceiver: capture, capturedKey: keySlot);
        EmitBranch(end.Id);
        _currentBlock = ordinary;
        GenerateCallCore(call, capture, keySlot, testedBox: true, testedDate: true, testedWellFormed: true);
        EmitBranch(end.Id);
        _currentBlock = end;
    }

    private static string? BoundWellFormedTarget(BoundMemberAccessExpression member) =>
        member.Member is MethodSymbol { DeclaringClassName: "String", IsStatic: false } &&
        (IsStringReceiver(member.Object.Type) || IsStringLiteralReceiver(member.Object.Type))
            ? StringValueOperand.WellFormedTarget(member.Member.Name) : null;

    private static bool IsStringMemberCandidate(BoundMemberAccessExpression member, bool includeLiteralReceiver = false) =>
        BoundWellFormedTarget(member) != null || IsStringMethodName(member.Member.Name) &&
        (IsStringReceiver(member.Object.Type) || member.Object.Type is TsAnyType ||
            (includeLiteralReceiver && IsStringLiteralReceiver(member.Object.Type)));

    private static BoundNode? GetStringReferenceTarget(BoundCallExpression call, bool hasSpread) => call.Callee switch
    {
        BoundMemberAccessExpression member when (hasSpread || call.IsNullConditional) && IsStringMemberCandidate(member, includeLiteralReceiver: true)
            => member.Object,
        BoundIndexExpression { IsMapStorage: false } index when IsStringReceiver(index.Object.Type) || IsStringLiteralReceiver(index.Object.Type)
            => index.Object,
        BoundIndexExpression { IsMapStorage: false, Object.Type: TsAnyType, Index: BoundLiteralExpression { Value: string key } } index
            when IsStringMethodName(key) => index.Object,
        _ => null,
    };

    private void GenerateOptionalStringDotCall(BoundCallExpression call, BoundMemberAccessExpression member, int? receiverSlot)
    {
        // Preserve the existing managed/erased dot fallback on a live receiver.
        // Only the syntactic receiver guard for a represented String selector is new.
        GenerateExpressionOrLoadCaptured(member.Object, receiverSlot);
        var func = _currentFunction!;
        var skip = func.CreateBlock();
        var invoke = func.CreateBlock();
        var end = func.CreateBlock();
        _currentBlock!.Instructions.Add(new Instruction(Opcode.NullCheck));
        EmitBranchTrue(skip.Id);
        EmitBranch(invoke.Id);
        _currentBlock = skip;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
        EmitBranch(end.Id);
        _currentBlock = invoke;
        foreach (var argument in call.Arguments) GenerateExpression(argument);
        var qualified = member.Member is MethodSymbol { DeclaringClassName: "String" };
        _currentBlock.Instructions.Add(new Instruction(qualified ? Opcode.Call : Opcode.CallVirt,
            0, call.Arguments.Count + 1, qualified ? BoundWellFormedTarget(member) ?? $"String::{member.Member.Name}" : member.Member.Name));
        EmitBranch(end.Id);
        _currentBlock = end;
    }

    private void GenerateBigIntMemberCall(BoundCallExpression call, BoundMemberAccessExpression member,
        int? receiverSlot, int? keySlot)
    {
        if (member.IsNativeBigIntStatic)
        {
            if (!member.IsNullConditional && !call.IsNullConditional &&
                !call.Arguments.Any(argument => argument is BoundSpreadExpression))
            {
                GenerateMemberAccess(member, receiverSlot);
                foreach (var argument in call.Arguments) GenerateExpression(argument);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.CallDynamic, call.Arguments.Count));
                return;
            }
            GenerateMemberReferenceCall(call, member.Object, BigIntValueOperand.Invoke,
                guardStringReceiver: member.IsNullConditional, capturedReceiver: receiverSlot);
            return;
        }

        int capture = receiverSlot ?? _tempCounter++;
        if (receiverSlot is null)
        {
            GenerateExpression(member.Object);
            EmitStoreLocal(capture);
        }
        var fn = _currentFunction!;
        var selected = fn.CreateBlock();
        var fallback = fn.CreateBlock();
        var end = fn.CreateBlock();
        if (member.IsNullConditional)
        {
            var probe = fn.CreateBlock();
            var skip = fn.CreateBlock();
            EmitLoadLocal(capture);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NullCheck));
            EmitBranchTrue(skip.Id);
            EmitBranch(probe.Id);
            _currentBlock = skip;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            EmitBranch(end.Id);
            _currentBlock = probe;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        }

        EmitLoadLocal(capture);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_String, 0, 0, member.Member.Name));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Call, 0, 2, BigIntValueOperand.CanSelect));
        EmitBranchTrue(selected.Id);
        EmitBranch(fallback.Id);
        _currentBlock = selected;
        GenerateMemberReferenceCall(call, member.Object, BigIntValueOperand.Invoke, capturedReceiver: capture);
        EmitBranch(end.Id);
        _currentBlock = fallback;
        GenerateCallCore(call, capture, keySlot, testedBox: true, testedDate: true, testedWellFormed: true, testedBigInt: true);
        EmitBranch(end.Id);
        _currentBlock = end;
    }

    private void GenerateMemberReferenceCall(BoundCallExpression call, BoundNode target,
        string? helper = InvokeSetMemberReference, bool guardStringReceiver = false,
        int? capturedReceiver = null, int? capturedKey = null, bool boxedString = false)
    {
        // Keep the original receiver under the loaded value. Evaluate the key
        // (if any) and the property lookup before the argument expressions.
        int receiverSlot = capturedReceiver ?? _tempCounter++;
        if (capturedReceiver is null)
        {
            GenerateExpression(target);
            EmitStoreLocal(receiverSlot);
        }
        if (!guardStringReceiver)
        {
            GenerateMemberReferenceFromSlot(call, helper, receiverSlot, capturedKey, capturedReceiver is null, boxedString);
            return;
        }

        EmitLoadLocal(receiverSlot);
        var func = _currentFunction!;
        var skip = func.CreateBlock();
        var load = func.CreateBlock();
        var end = func.CreateBlock();
        _currentBlock!.Instructions.Add(new Instruction(Opcode.NullCheck));
        EmitBranchTrue(skip.Id);
        EmitBranch(load.Id);
        _currentBlock = skip;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
        EmitBranch(end.Id);
        _currentBlock = load;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        GenerateMemberReferenceFromSlot(call, helper, receiverSlot, capturedKey, capturedReceiver is null, boxedString);
        EmitBranch(end.Id);
        _currentBlock = end;
    }

    private void GenerateMemberReferenceFromSlot(BoundCallExpression call, string? helper, int receiverSlot,
        int? keySlot, bool allowMapDispatch, bool boxedString)
    {
        EmitLoadLocal(receiverSlot);
        if (call.Callee is BoundIndexExpression index)
            GenerateIndex(index, receiverSlot, keySlot, allowMapDispatch);
        else if (helper == InvokeStringMemberReference && call.Callee is BoundMemberAccessExpression member &&
            (IsStringLiteralReceiver(member.Object.Type) || boxedString))
        {
            // This call already guarded an optional receiver; look up the
            // callable on the capture, not via the detached value shortcut.
            EmitLoadLocal(receiverSlot);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, GetRuntimeFieldName(member.Member))
            { ReadsMember = true });
        }
        else
            GenerateMemberAccess((BoundMemberAccessExpression)call.Callee, receiverSlot);

        GenerateSelectedMemberInvocation(call, helper);
    }

    private void GenerateSelectedMemberInvocation(BoundCallExpression call, string? helper)
    {
        if (!call.IsNullConditional)
        {
            EmitMemberReferenceInvocation(call.Arguments, helper);
            return;
        }

        var function = _currentFunction!;
        var nullBlock = function.CreateBlock();
        var invokeBlock = function.CreateBlock();
        var endBlock = function.CreateBlock();
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
        EmitBranchTrue(nullBlock.Id);
        EmitBranch(invokeBlock.Id);

        _currentBlock = nullBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // duplicated callable
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // callable
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // receiver
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
        EmitBranch(endBlock.Id);

        _currentBlock = invokeBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // duplicated callable
        EmitMemberReferenceInvocation(call.Arguments, helper);
        EmitBranch(endBlock.Id);

        _currentBlock = endBlock;
    }

    private void GenerateOptionalSetReceiverCall(BoundCallExpression call, BoundMemberAccessExpression member, bool hasSpread)
    {
        // s?.method(args): test the actual typed Set receiver before evaluating
        // args. Do not alter generic erased/managed optional chaining.
        GenerateExpression(member.Object);
        var function = _currentFunction!;
        var nullBlock = function.CreateBlock();
        var invokeBlock = function.CreateBlock();
        var endBlock = function.CreateBlock();
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
        EmitBranchTrue(nullBlock.Id);
        EmitBranch(invokeBlock.Id);

        _currentBlock = nullBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
        EmitBranch(endBlock.Id);

        _currentBlock = invokeBlock;
        if (hasSpread)
        {
            // The extra receiver produces the member value, leaving the
            // original receiver underneath for the existing Call adapter.
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, member.Member.Name)
            { ReadsMember = true });
            EmitMemberReferenceInvocation(call.Arguments, InvokeSetMemberReference);
        }
        else
        {
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            foreach (var argument in call.Arguments)
                GenerateExpression(argument);
            _currentBlock.Instructions.Add(new Instruction(Opcode.Call, 0, call.Arguments.Count + 1, $"Set::{member.Member.Name}"));
        }
        EmitBranch(endBlock.Id);
        _currentBlock = endBlock;
    }

    private void EmitMemberReferenceInvocation(IReadOnlyList<BoundNode> arguments, string? helper)
    {
        GenerateArgumentArray(arguments);
        _currentBlock!.Instructions.Add(helper is null
            ? new Instruction(Opcode.GCallMember)
            : new Instruction(Opcode.Call, 0, 3, helper));
    }

    private void GenerateSpreadCall(BoundCallExpression call, int? receiverSlot = null, int? keySlot = null)
    {
        if (call.Callee is BoundVariableExpression { Symbol: FunctionSymbol funcSym, IsNativeBigIntRoot: false })
        {
            var target = funcSym.EmitName;
            if (_capturesByFunction.TryGetValue(target, out var calleeCaptures))
                EmitClosureCreation(target, calleeCaptures);
            else
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, target));
        }
        else
        {
            GenerateCallCallee(call.Callee, receiverSlot, keySlot);
        }

        GenerateArgumentArray(call.Arguments);
        _currentBlock!.Instructions.Add(new Instruction(Opcode.CallDynamicArray));
    }

    private void GenerateArgumentArray(IReadOnlyList<BoundNode> arguments)
    {
        _currentBlock!.Instructions.Add(new Instruction(Opcode.NewArray, 0));
        foreach (var argument in arguments)
        {
            _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
            if (argument is BoundSpreadExpression spread)
            {
                GenerateExpression(spread.Expression);
                _currentBlock.Instructions.Add(new Instruction(Opcode.ArrayAppendSpread));
            }
            else
            {
                GenerateExpression(argument);
                _currentBlock.Instructions.Add(new Instruction(Opcode.ArrayAppend));
            }
        }
    }

    private void GenerateOptionalCall(BoundCallExpression call, int? receiverSlot = null, int? keySlot = null)
    {
        // `fn?.(arg())`: evaluate the callee once; do not evaluate arguments
        // if it is nullish. Optional member calls use the resolved property value.
        // A syntactic optional callee is not an ordinary lexical value acquisition.
        if (receiverSlot is null && call.Callee is BoundVariableExpression { NativeNumberOrigin: NumberOrigin.LoadNumber } variable)
            GenerateVariableLoad(variable, allowNumberLoad: false);
        else
            GenerateCallCallee(call.Callee, receiverSlot, keySlot);
        var func = _currentFunction!;
        var nullBlock = func.CreateBlock();
        var invokeBlock = func.CreateBlock();
        var endBlock = func.CreateBlock();

        _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
        EmitBranchTrue(nullBlock.Id);
        EmitBranch(invokeBlock.Id);

        _currentBlock = nullBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        if (!TryEmitChainExit(call))
        {
            // ECMAScript optional chaining produces undefined, not null.
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            EmitBranch(endBlock.Id);
        }

        _currentBlock = invokeBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        if (call.Arguments.Any(arg => arg is BoundSpreadExpression))
        {
            GenerateArgumentArray(call.Arguments);
            _currentBlock.Instructions.Add(new Instruction(Opcode.CallDynamicArray));
        }
        else
        {
            for (int i = 0; i < call.Arguments.Count; i++)
                GenerateExpression(call.Arguments[i]);
            _currentBlock.Instructions.Add(new Instruction(Opcode.CallDynamic, call.Arguments.Count));
        }
        EmitBranch(endBlock.Id);

        _currentBlock = endBlock;
    }

    private void GenerateExpressionOrLoadCaptured(BoundNode expression, int? slot)
    {
        if (slot is int captured)
            EmitLoadLocal(captured);
        else
            GenerateExpression(expression);
    }

    // Known Maps address storage by raw key. A generic index remains a
    // runtime dispatch, where the spelling "size" is the native property.
    // Literal loads and unary negation of a literal cannot return an
    // ordinary object. Preserve their original encodings (including -0).
    private static bool IsFixedLiteralIndexKey(BoundNode key) =>
        key is BoundLiteralExpression or BoundUnaryExpression
            { Operator: TokenKind.Minus, Operand: BoundLiteralExpression };

    private void EmitLoadIndex(bool mapStorage, bool erased = false, bool ordinaryKey = false)
    {
        if (!mapStorage && erased) EmitGuardedMapIndex(Opcode.LoadElement, MapReadMember, 2, ordinaryKey);
        else _currentBlock!.Instructions.Add(mapStorage
            ? new Instruction(Opcode.Call, 0, 2, "Map::get")
            : new Instruction(Opcode.LoadElement) { AllowOrdinaryIndexKey = ordinaryKey });
    }

    private void EmitStoreIndex(bool mapStorage, bool erased = false, bool ordinaryKey = false)
    {
        if (mapStorage)
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 3, "Map::set"));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        }
        else if (erased) EmitGuardedMapIndex(Opcode.StoreElement, MapWriteMember, 3, ordinaryKey);
        else _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreElement) { AllowOrdinaryIndexKey = ordinaryKey });
    }

    private void EmitDeleteIndex(bool mapStorage, bool erased, bool ordinaryDelete)
    {
        if (!mapStorage && erased) EmitGuardedMapIndex(Opcode.DeleteIndex, MapDeleteMember, 2, ordinaryDelete: ordinaryDelete);
        else _currentBlock!.Instructions.Add(mapStorage
            ? new Instruction(Opcode.Call, 0, 2, "Map::delete")
            : new Instruction(Opcode.DeleteIndex) { AllowOrdinaryOwnDelete = ordinaryDelete });
    }

    private void EmitGuardedMapIndex(Opcode original, string operation, int arity, bool ordinaryKey = false,
        bool ordinaryDelete = false)
    {
        // The original operation's already-evaluated operands are on the stack.
        int valueSlot = -1;
        if (arity == 3)
        {
            valueSlot = _tempCounter++;
            EmitStoreLocal(valueSlot);
        }
        int key = _tempCounter++;
        int receiver = _tempCounter++;
        EmitStoreLocal(key);
        EmitStoreLocal(receiver);
        EmitLoadLocal(receiver);
        EmitLoadLocal(key);
        EmitMapOperation(MapSelectorTest, 2);

        var fn = _currentFunction!;
        var selected = fn.CreateBlock();
        var fallback = fn.CreateBlock();
        var join = fn.CreateBlock();
        EmitBranchTrue(selected.Id);
        EmitBranch(fallback.Id);

        _currentBlock = selected;
        Reload();
        EmitMapOperation(operation, arity);
        if (arity == 3) _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        EmitBranch(join.Id);

        _currentBlock = fallback;
        Reload();
        _currentBlock.Instructions.Add(new Instruction(original)
        { AllowOrdinaryIndexKey = ordinaryKey, AllowOrdinaryOwnDelete = ordinaryDelete });
        EmitBranch(join.Id);
        _currentBlock = join;

        void Reload()
        {
            EmitLoadLocal(receiver);
            EmitLoadLocal(key);
            if (arity == 3) EmitLoadLocal(valueSlot);
        }
    }

    private void GenerateIndex(BoundIndexExpression index, int? objectSlot = null, int? indexSlot = null, bool allowMapDispatch = true, bool ordinaryKey = false)
    {
        NoteElementRead(index.Index);
        GenerateExpressionOrLoadCaptured(index.Object, objectSlot);
        if (!index.IsNullConditional)
        {
            GenerateExpressionOrLoadCaptured(index.Index, indexSlot);
            EmitLoadIndex(index.IsMapStorage, allowMapDispatch && IsEligibleErasedMapIndex(index.Object.Type, index.Index), ordinaryKey);
            return;
        }

        var func = _currentFunction!;
        var nullBlock = func.CreateBlock();
        var loadBlock = func.CreateBlock();
        var endBlock = func.CreateBlock();
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
        _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
        EmitBranchTrue(nullBlock.Id);
        EmitBranch(loadBlock.Id);

        _currentBlock = nullBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        // ECMAScript optional chaining produces undefined, not null.
        _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
        EmitBranch(endBlock.Id);

        _currentBlock = loadBlock;
        _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        GenerateExpressionOrLoadCaptured(index.Index, indexSlot);
        EmitLoadIndex(index.IsMapStorage, allowMapDispatch && IsEligibleErasedMapIndex(index.Object.Type, index.Index), ordinaryKey);
        EmitBranch(endBlock.Id);
        _currentBlock = endBlock;
    }

    private void GenerateNew(BoundNewExpression newExpr)
    {
        if (newExpr.OrdinaryErrorConstruction is { } pair)
        {
            if (!ReferenceEquals(newExpr.ConstructedType, pair.Owner.Symbol.ClassType) ||
                newExpr.DeclaredInstanceofAllocation != null)
                throw new InvalidOperationException("Invalid ordinary Error subclass allocation");
            _errorAllocations.Add(pair);
            foreach (var argument in newExpr.Arguments)
                GenerateExpression(argument);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NewObject, 0, newExpr.Arguments.Count, pair.Key));
            return;
        }

        if (newExpr.IsNativeTextEncoder)
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, TextEncoderOperand.Construct));
            return;
        }

        if (newExpr.IsNativeStringBox)
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, StringValueOperand.Acquire));
            GenerateArgumentArray(newExpr.Arguments);
            _currentBlock.Instructions.Add(new Instruction(Opcode.Call, 0, 2, StringValueOperand.ConstructBox));
            return;
        }

        var className = GetClassName(newExpr.ConstructedType);

        for (int i = 0; i < newExpr.Arguments.Count; i++)
            GenerateExpression(newExpr.Arguments[i]);

        if (newExpr.DeclaredInstanceofAllocation is { } declaration)
        {
            _currentBlock!.Instructions.Add(new Instruction(DeclaredClassIROpcodes.New,
                _declaredClassRows[declaration], newExpr.Arguments.Count));
            return;
        }

        var op = new Instruction(Opcode.NewObject, 0, newExpr.Arguments.Count,
            newExpr.IsProvenBuiltinUrlSearchParams ? UrlSearchParamsOperand.Construct
            : newExpr.IsProvenBuiltinDate ? DateMemberOperand.Construct : className);
        _currentBlock!.Instructions.Add(op);
        if (newExpr.TaggedDeclaredAllocation != null && !_taggedAllocations.TryAdd(newExpr, op))
            _taggedAllocations[newExpr] = null; // ambiguous producer
        if (newExpr.Uint8LengthDeclaration is { } candidate)
            _uint8LengthAllocations.Add((op, candidate));
        if (newExpr.MathDeclaredAllocation is { } symbol && _mathHookClasses.Contains(symbol) &&
            string.Equals(className, symbol.Name, StringComparison.Ordinal))
            _mathAllocations.Add((op, symbol));
    }

    private void GenerateObjectLiteral(BoundObjectLiteralExpression objLit)
    {
        _currentBlock!.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "Object") { IsOrdinaryObjectLiteral = true });

        foreach (var prop in objLit.Properties)
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            if (prop.IsSpread)
            {
                GenerateExpression(prop.Value);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.CopyObjectFields));
            }
            else if (prop.IsComputed)
            {
                // STORE_ELEMENT takes target, key, value. Evaluate the key before
                // the value, and each exactly once, matching object-literal
                // evaluation order in JavaScript.
                GenerateExpression(prop.ComputedKey!);
                GenerateExpression(prop.Value);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreElement));
            }
            else
            {
                GenerateExpression(prop.Value);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, prop.Key));
            }
        }
    }

    private void GenerateAssignment(BoundAssignmentExpression assign)
    {
        // RT-87: `a.x ||= v` and `a[k] ??= v` store only when the operator takes the right side, and
        // evaluate the receiver and key once; a setter must not run otherwise.
        if (assign.Value is BoundBinaryExpression
                { Operator: TokenKind.AmpersandAmpersand or TokenKind.PipePipe or TokenKind.QuestionQuestion } logical &&
            ReferenceEquals(logical.Left, assign.Target) &&
            assign.Target is BoundMemberAccessExpression { Member: FieldSymbol or PropertySymbol } or BoundIndexExpression)
        {
            GenerateLogicalAssignment(assign, logical);
            return;
        }

        // The Binder shares this node only when it desugars a compound
        // assignment. Textually identical operands in a plain assignment
        // are bound independently and must retain their own evaluation.
        var compound = assign.Value is BoundBinaryExpression bin &&
            ReferenceEquals(bin.Left, assign.Target) &&
            bin.Operator is TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash
                or TokenKind.Percent or TokenKind.StarStar or TokenKind.Ampersand or TokenKind.Pipe
                or TokenKind.Caret or TokenKind.ShiftLeft or TokenKind.ShiftRight
            ? bin
            : null;

        if (assign.Target is BoundMemberAccessExpression memberAccess &&
            memberAccess.Member is FieldSymbol or PropertySymbol)
        {
            if (memberAccess.Member is FieldSymbol { IsStatic: true } staticField)
            {
                GenerateExpression(assign.Value);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0,
                    staticField.RuntimeName ?? $"$static:{staticField.Name}"));
                return;
            }

            // RT-87: an abstract accessor has no function of its own; the store is resolved by name.
            if (memberAccess.Member is PropertySymbol { HasSetter: true, IsAbstract: false } prop)
            {
                // Ciclo 8: el Call al setter desapila receptor + valor y apila
                // Void, así que un Dup pelado antes del Call dejaría [obj, Void].
                // Se guarda una copia del valor en un temporal, se descarta el
                // Void con Pop y se recarga el valor asignado como valor de la
                // expresión. Receptor y valor se evalúan una sola vez.
                // Ciclo 9 (V, opción (b), §2.2): el setter se genera con el
                // parámetro fantasma `this` en el slot 0 y su parámetro en
                // el 1; el receptor ficticio `Void` ocupa el slot 0 cuando
                // el acceso es estático, y el `argCount` pasa a ser 2 en
                // ambos caminos.
                int tmpVal = _tempCounter++;
                if (!prop.IsStatic && compound is not null)
                {
                    int receiverSlot = _tempCounter++;
                    GenerateExpression(memberAccess.Object);
                    EmitStoreLocal(receiverSlot);
                    EmitLoadLocal(receiverSlot);
                    GenerateBinary(compound, () => GenerateMemberAccess(memberAccess, receiverSlot));
                }
                else
                {
                    if (!prop.IsStatic)
                        GenerateExpression(memberAccess.Object);
                    else
                        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
                    GenerateExpression(assign.Value);
                }
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                EmitStoreLocal(tmpVal);
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 2,
                    prop.SetterName ?? $"{prop.DeclaringClassName}::set:{prop.Name}"));
                _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
                EmitLoadLocal(tmpVal);
                return;
            }

            // Ciclo 8 (corrección al plan §2.2, ver implementation-c.md):
            // StoreField desapila valor y objeto, así que un Dup pelado sobre
            // [obj, val, val] haría que el Store consumiera el valor duplicado
            // como si fuera el objeto. Se guarda el valor en un temporal y se
            // reconstruye [val, obj, val] antes del Store (mismo patrón que
            // GenerateMemberIncrement del ciclo 7). Objeto y valor se evalúan
            // una sola vez, en el mismo orden que antes.
            int tmpMemberObj = _tempCounter++;
            int tmpMemberVal = _tempCounter++;
            GenerateExpression(memberAccess.Object);
            EmitStoreLocal(tmpMemberObj);
            if (compound is not null)
                GenerateBinary(compound, () => GenerateMemberAccess(memberAccess, tmpMemberObj));
            else
                GenerateExpression(assign.Value);
            EmitStoreLocal(tmpMemberVal);
            EmitLoadLocal(tmpMemberVal);
            EmitLoadLocal(tmpMemberObj);
            EmitLoadLocal(tmpMemberVal);
            var runtimeName = memberAccess.Member is FieldSymbol field
                ? field.RuntimeName ?? field.Name
                : memberAccess.Member.Name;
            _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, runtimeName));
        }
        else if (assign.Target is BoundIndexExpression indexTarget)
        {
            // Ciclo 8 (corrección al plan §2.2, ver implementation-c.md):
            // StoreElement desapila valor, índice y objetivo; un Dup pelado
            // sobre [obj, idx, val, val] consumiría el duplicado como
            // objetivo. Se reconstruye [val, obj, idx, val] con temporales
            // (mismo patrón que GenerateIndexIncrement del ciclo 7).
            int tmpIndexObj = _tempCounter++;
            int tmpIndexIdx = _tempCounter++;
            int tmpIndexVal = _tempCounter++;
            GenerateExpression(indexTarget.Object);
            EmitStoreLocal(tmpIndexObj);
            GenerateExpression(indexTarget.Index);
            EmitStoreLocal(tmpIndexIdx);
            if (compound is not null)
                GenerateBinary(compound, () => GenerateIndex(indexTarget, tmpIndexObj, tmpIndexIdx));
            else
                GenerateExpression(assign.Value);
            EmitStoreLocal(tmpIndexVal);
            EmitLoadLocal(tmpIndexVal);
            EmitLoadLocal(tmpIndexObj);
            EmitLoadLocal(tmpIndexIdx);
            EmitLoadLocal(tmpIndexVal);
            EmitStoreIndex(indexTarget.IsMapStorage, IsEligibleErasedMapIndex(indexTarget.Object.Type, indexTarget.Index),
                assign.IsSourceSimpleIndexWrite && !IsFixedLiteralIndexKey(indexTarget.Index));
        }
        else if (assign.Target is BoundVariableExpression boxedTarget && IsBoxedSymbol(boxedTarget.Symbol))
        {
            // Ciclo 8 (corrección al plan §2.2, ver implementation-c.md):
            // igual que el camino miembro: StoreField desapila valor y
            // objeto (la caja); se reconstruye [val, box, val].
            int tmpBoxSlot = _tempCounter++;
            int tmpBoxVal = _tempCounter++;
            EmitLoadLocal(GetBoxSlot(boxedTarget.Symbol));
            EmitStoreLocal(tmpBoxSlot);
            GenerateExpression(assign.Value);
            EmitStoreLocal(tmpBoxVal);
            EmitLoadLocal(tmpBoxVal);
            EmitLoadLocal(tmpBoxSlot);
            EmitLoadLocal(tmpBoxVal);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
        }
        else
        {
            GenerateExpression(assign.Value);

            if (assign.Target is BoundVariableExpression varExpr)
            {
                // Ciclo 8: la asignación vale el valor asignado (neto +1); el
                // Dup conserva una copia a través del Store, que consume la
                // de arriba.
                // Ciclo 9 (§8.1): el Dup va solo dentro de cada rama con
                // Store. Sin variable reconocida (objetivo inválido: función,
                // clase, ...) no hay Store y el valor ya queda como neto +1;
                // un Dup antes de la dispatch dejaría neto +2 y filtraría un
                // slot por asignación en bucle.
                if (varExpr.Symbol is LocalSymbol local)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                    if (IsModuleGlobalSymbol(local))
                        _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreGlobal, 0, 0, GetModuleGlobalKey(local)));
                    else
                        _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreLocal, GetLocalIndex(local)));
                }
                else if (varExpr.Symbol is ParameterSymbol param)
                {
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
                    _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreLocal, GetParameterIndex(param)));
                }
                // Cualquier otro símbolo (FunctionSymbol, ClassSymbol, ...):
                // sin Store y sin Dup. El valor ya queda como neto +1, que es
                // el valor de la asignación; en posición de sentencia lo
                // equilibra el Pop de GenerateStatement (ciclo 8, §2.4a).
            }
        }
    }

    private static bool CanEmitScopedDestructuring(BoundDestructuringAssignmentExpression assign) =>
        assign.ScopedSteps is not null && assign.Temporaries.Count == 1 &&
        assign.Assignments.All(a => a.Target is BoundVariableExpression
            { Symbol: LocalSymbol { IsModuleScoped: false } or ParameterSymbol } target && !IsBoxedSymbol(target.Symbol));

    private void GenerateDestructuringAssignment(BoundDestructuringAssignmentExpression assign)
    {
        foreach (var temporary in assign.Temporaries)
            GenerateVariableDeclaration(temporary);

        if (CanEmitScopedDestructuring(assign))
        {
            foreach (var step in assign.ScopedSteps!)
            {
                if (step is BoundVariableDeclaration capture)
                    GenerateVariableDeclaration(capture);
                else
                    EmitDestructuringWrite((BoundAssignmentExpression)step);
            }
        }
        else
        {
            foreach (var assignment in assign.Assignments)
                EmitDestructuringWrite(assignment);
        }

        GenerateExpression(assign.Result);
    }

    private void EmitDestructuringWrite(BoundAssignmentExpression assignment)
    {
        GenerateAssignment(assignment);
        // Each inner assignment leaves its assigned value; only the RHS is the
        // value of the whole destructuring expression.
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Pop));
    }

    private void GenerateMemberAccess(BoundMemberAccessExpression member, int? objectSlot = null)
    {
        if (member.NativeDateStatic != DateStaticSelector.None)
        {
            var name = member.NativeDateStatic switch
            {
                DateStaticSelector.Now => DateStaticOperand.Now,
                DateStaticSelector.Parse => DateStaticOperand.Parse,
                DateStaticSelector.Utc => DateStaticOperand.Utc,
                _ => throw new InvalidOperationException("Unknown native Date static selector"),
            };
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadFunc, 0, 0, name));
            return;
        }

        // Ciclo 10 (W, W-8, Rev 2 R1): el método como valor es su función.
        // El receptor NO se emite: la llamada por valor antepone el receptor
        // `Void` en `InvokeCallable`. Solo cuando se conoce la clase
        // declarante; con receptor de tipo interfaz (DeclaringClassName ==
        // null) se mantiene el comportamiento actual. Y solo en accesos NO
        // opcionales: este atajo no se aplica a accesos con `?.`.
        // Consecuencia: `C?.f` como valor deja el valor-clase (W-7) en vez
        // del método; arreglar ese caso es otro ciclo.
        bool nativeMapMember = IsNativeMapMember(member);
        bool nativeSetMember = IsNativeSetMember(member);
        bool nativeDateMember = member.IsNativeDateMutator || member.IsNativeDateLocalReader;
        bool nativeStringMember = member.Member is MethodSymbol { DeclaringClassName: "String" } &&
            (IsStringReceiver(member.Object.Type) || IsStringBoxReceiver(member.Object.Type) ||
                BoundWellFormedTarget(member) != null);
        if (IsScriptMethodRead(member))
        {
            GenerateMethodValue(member, objectSlot);
            return;
        }

        if (member.Member is MethodSymbol methodSym && methodSym.DeclaringClassName != null
            && !member.IsNullConditional && !nativeSetMember && !nativeStringMember && !nativeMapMember && !nativeDateMember)
        {
            var load = new Instruction(Opcode.LoadFunc, 0, 0,
                $"{methodSym.DeclaringClassName}::{methodSym.RuntimeName ?? methodSym.Name}");
            _currentBlock!.Instructions.Add(load);
            if (member.ManagedMethodDefinition is { } managed)
                _taggedLoads.Add((load, managed));
            if (member.TypedDotDeclaration is { Getter: false } candidate)
                _dotLoads.Add((_currentFunction!, load, candidate));
            return;
        }

        if (member.Member is FieldSymbol { IsStatic: true } staticField)
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadGlobal, 0, 0,
                staticField.RuntimeName ?? $"$static:{staticField.Name}"));
            return;
        }

        // RT-87: an abstract accessor has no function of its own; the read falls through to LoadField.
        if (member.Member is PropertySymbol { HasGetter: true, IsAbstract: false } prop)
        {
            // Ciclo 9 (V, opción (b), §2.2): el getter se genera con el
            // parámetro fantasma `this` en el slot 0; el receptor ficticio
            // `Void` lo ocupa cuando el acceso es estático. Un getter no
            // tiene parámetros explícitos y ningún builtin tiene accessors,
            // así que el ficticio es incondicional aquí y el `argCount` pasa
            // a ser 1 en ambos caminos.
            if (!prop.IsStatic)
            {
                GenerateExpressionOrLoadCaptured(member.Object, objectSlot);
                if (!member.IsNullConditional && NeedsReceiverGuard(member.Object))
                    _currentBlock!.Instructions.Add(new Instruction(NullishReceiverIROpcodes.Check, 0, 0, prop.Name));
            }
            else
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 1,
                prop.GetterName ?? $"{prop.DeclaringClassName}::get:{prop.Name}"));
            return;
        }

        GenerateExpressionOrLoadCaptured(member.Object, objectSlot);

        if (IsStructuralRegexTest(member))
        {
            // Structural shape only authorizes asking the VM. Only a nominal
            // native receiver produces test; ordinary receivers keep the
            // preexisting structural method-value result.
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 1, ReadTypedRegexTestReference));
            return;
        }

        bool native = nativeSetMember || nativeStringMember || nativeMapMember || nativeDateMember;
        if (member.Member is not (FieldSymbol or PropertySymbol) && !IsInterfaceMethodRead(member) && !native)
            return;
        var read = !native && IsInterfaceMethodRead(member)
            ? new Instruction(Opcode.Call, 0, 1, MethodOperand.InterfaceRead(GetRuntimeFieldName(member.Member)))
            : new Instruction(Opcode.LoadField, 0, 0, GetRuntimeFieldName(member.Member))
            {
                ReadsMember = member.Member is not (FieldSymbol or PropertySymbol) || MayHoldFunction(member.Member.Type)
            };

        if (member.IsNullConditional)
        {
            // obj?.field — yield undefined without reading the field when obj is nullish.
            var func = _currentFunction!;
            var nullBlock = func.CreateBlock();
            var loadBlock = func.CreateBlock();
            var endBlock = func.CreateBlock();

            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
            // NullCheck peeks; the boolean sits above the duplicated object.
            EmitBranchTrue(nullBlock.Id);
            EmitBranch(loadBlock.Id);

            _currentBlock = nullBlock;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // duplicated obj
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // original obj
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            EmitBranch(endBlock.Id);

            _currentBlock = loadBlock;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop)); // duplicated obj
            _currentBlock.Instructions.Add(read);
            EmitBranch(endBlock.Id);

            _currentBlock = endBlock;
            return;
        }

        _currentBlock!.Instructions.Add(read);
    }

    // RT-97: a member that can be a method of the receiver: an instance method of a script class, or
    // any instance member of a receiver whose class the static type does not tell.
    private static bool IsAppliedMember(BoundMemberAccessExpression member)
    {
        if (IsScriptMethodRead(member))
            return true;
        if (member.IsNativeStringFactory || member.NativeDateStatic != DateStaticSelector.None ||
            member.Member is not (FieldSymbol { IsStatic: false } or PropertySymbol { IsStatic: false } or
                MethodSymbol { IsStatic: false, DeclaringClassName: null }))
            return false;
        return MayHaveMethods(member.Object.Type);
    }

    private static bool MayHaveMethods(TsType type)
    {
        while (type is TsNullableType nullable) type = nullable.ElementType;
        if (type is TsGenericType generic) type = generic.Definition;
        return type is TsAnyType or TsInterfaceType or TsUnionType or TsTypeParameter or TsIntersectionType;
    }

    private void GenerateMethodApply(BoundCallExpression call, BoundMemberAccessExpression member,
        int? receiverSlot, bool hasSpread)
    {
        // A variable or `this` is read twice; any other receiver is evaluated once into a temporary.
        if (receiverSlot is null && member.Object is BoundThisExpression or
            BoundVariableExpression { Symbol: not (ClassSymbol or FunctionSymbol) })
        {
            GenerateExpression(member.Object);
            GenerateMemberAccess(member);
        }
        else
        {
            int receiver = receiverSlot ?? _tempCounter++;
            if (receiverSlot is null)
            {
                GenerateExpression(member.Object);
                EmitStoreLocal(receiver);
            }
            EmitLoadLocal(receiver);
            GenerateMemberAccess(member, receiver);
        }
        GenerateApply(call, hasSpread);
    }

    // The field or property under the type assertions a callee is written with, when the compilation
    // has methods it can hold. These assertions emit nothing.
    private BoundMemberAccessExpression? AssertedMember(BoundNode callee)
    {
        if (!_classNames.HasInstanceMethods || callee is not BoundCastExpression)
            return null;
        while (callee is BoundCastExpression { TruncatesToInteger: false, RequiresNonNullish: false, CoercesToBigInt: false } cast)
            callee = cast.Operand;
        return callee is BoundMemberAccessExpression
        {
            IsNullConditional: false, Member: FieldSymbol { IsStatic: false } or PropertySymbol { IsStatic: false },
            Object: not (BoundSuperExpression or BoundVariableExpression { Symbol: ClassSymbol or LocalSymbol { ClassValue: not null } })
        } member && (member.Object.Type is TsClassType or TsNullableType { ElementType: TsClassType } ||
            MayHaveMethods(member.Object.Type)) ? member : null;
    }

    private bool NamesMethod(BoundIndexExpression element)
    {
        if (element is not { IsMapStorage: false, Index: BoundLiteralExpression { Value: string name } } ||
            !_classNames.IsInstanceMethod(name) ||
            element.Object is BoundVariableExpression { Symbol: ClassSymbol or LocalSymbol { ClassValue: not null } })
            return false;
        var type = element.Object.Type;
        while (type is TsNullableType nullable) type = nullable.ElementType;
        return type is TsClassType || MayHaveMethods(type);
    }

    private void GenerateElementApply(BoundCallExpression call, BoundIndexExpression element, int? receiverSlot,
        int? keySlot, bool hasSpread)
    {
        int receiver = receiverSlot ?? _tempCounter++;
        if (receiverSlot is null)
        {
            GenerateExpression(element.Object);
            EmitStoreLocal(receiver);
        }
        EmitLoadLocal(receiver);
        GenerateIndex(element, receiver, keySlot, allowMapDispatch: false);
        GenerateApply(call, hasSpread);
    }

    // The receiver and the value read from it are on the stack.
    private void GenerateApply(BoundCallExpression call, bool hasSpread)
    {
        BasicBlock? end = null;
        if (call.IsNullConditional)
        {
            var function = _currentFunction!;
            var nullBlock = function.CreateBlock();
            var invoke = function.CreateBlock();
            end = function.CreateBlock();
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
            EmitBranchTrue(nullBlock.Id);
            EmitBranch(invoke.Id);

            _currentBlock = nullBlock;
            for (int i = 0; i < 3; i++)
                _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            if (!TryEmitChainExit(call))
            {
                _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
                EmitBranch(end.Id);
            }
            _currentBlock = invoke;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        }
        if (hasSpread)
        {
            GenerateArgumentArray(call.Arguments);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 3, MethodOperand.ApplySpread));
        }
        else
        {
            foreach (var argument in call.Arguments)
                GenerateExpression(argument);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Call, 0, 2 + call.Arguments.Count,
                MethodOperand.ApplyPositional));
        }
        if (end != null)
        {
            EmitBranch(end.Id);
            _currentBlock = end;
        }
    }

    // RT-97: an instance method of a script class read as a value.
    private static bool IsScriptMethodRead(BoundMemberAccessExpression member) =>
        member.Member is MethodSymbol { IsStatic: false, IsPrivateName: false, DeclaringClassName: not null } method &&
        (method.HasManagedBody || method.HasNoBody) && member.Object is not BoundSuperExpression &&
        member.Object is not BoundVariableExpression { Symbol: ClassSymbol or LocalSymbol { ClassValue: not null } };

    // RT-97: a method of an interface or object type has no declaring class: its value is the
    // receiver's member, read by name.
    private static bool IsInterfaceMethodRead(BoundMemberAccessExpression member)
    {
        var type = member.Object.Type;
        while (type is TsNullableType nullable) type = nullable.ElementType;
        if (type is TsGenericType generic) type = generic.Definition;
        return member.Member is MethodSymbol { IsStatic: false, DeclaringClassName: null } &&
            type is TsInterfaceType or TsUnionType or TsTypeParameter or TsIntersectionType;
    }

    // RT-97: the runtime picks the method of the receiver's class. The declared method is loaded as
    // before, with the proofs of its site, and answers for a receiver that cannot name another.
    private void GenerateMethodValue(BoundMemberAccessExpression member, int? objectSlot)
    {
        var method = (MethodSymbol)member.Member;
        string name = method.RuntimeName ?? method.Name;
        GenerateExpressionOrLoadCaptured(member.Object, objectSlot);
        BasicBlock? end = null;
        if (member.IsNullConditional)
        {
            var function = _currentFunction!;
            var nullBlock = function.CreateBlock();
            var readBlock = function.CreateBlock();
            end = function.CreateBlock();
            _currentBlock!.Instructions.Add(new Instruction(Opcode.Dup));
            _currentBlock.Instructions.Add(new Instruction(Opcode.NullCheck));
            EmitBranchTrue(nullBlock.Id);
            EmitBranch(readBlock.Id);
            _currentBlock = nullBlock;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
            _currentBlock.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            EmitBranch(end.Id);
            _currentBlock = readBlock;
            _currentBlock.Instructions.Add(new Instruction(Opcode.Pop));
        }

        var load = new Instruction(Opcode.LoadFunc, 0, 0, $"{method.DeclaringClassName}::{name}");
        _currentBlock!.Instructions.Add(load);
        if (member.ManagedMethodDefinition is { } managed)
            _taggedLoads.Add((load, managed));
        if (member.TypedDotDeclaration is { Getter: false } candidate)
            _dotLoads.Add((_currentFunction!, load, candidate));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Call, 0, 2, MethodOperand.MethodValue(name)));
        if (end != null)
        {
            EmitBranch(end.Id);
            _currentBlock = end;
        }
    }

    // RT-55 stage 3b. Every receiver except the ones that can never be null: `this`, `super`, `new`, literals and
    // lambdas. Casts (`x!`, `x as C`), locals and parameters, index and call results, field reads and JSON/host data
    // all enter typed code where the static type can lie about null, so they are all guarded.
    private bool NeedsReceiverGuard(BoundNode receiver) => EmitNullishReceiverGuards && receiver is not
        (BoundThisExpression or BoundSuperExpression or BoundNewExpression or BoundLiteralExpression or
         BoundArrayLiteralExpression or BoundObjectLiteralExpression or BoundLambdaExpression);

    private static string GetRuntimeFieldName(Symbol member) => member switch
    {
        FieldSymbol field => field.RuntimeName ?? field.Name,
        PropertySymbol property => property.RuntimeName ?? property.Name,
        _ => member.Name
    };

    private string GetClassName(TsType type)
    {
        return type switch
        {
            TsClassType cls => cls.Name,
            TsNullableType nullable => GetClassName(nullable.ElementType),
            TsGenericType generic => GetClassName(generic.Definition),
            TsMapType => "Map",
            TsSetType => "Set",
            _ => "Unknown"
        };
    }

    // Emit helpers
    private void EmitLoadConst(int value) =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_I32, value));

    private void EmitLoadLocal(int index) =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadLocal, index));

    private void EmitStoreLocal(int index) =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.StoreLocal, index));

    private void EmitLoadArg(int index) =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadArg, index));

    private void EmitUnboxedReceiver(BoundReceiver? receiver)
    {
        switch (receiver?.Kind)
        {
            case BoundReceiverKind.OrdinaryInvocation:
            case BoundReceiverKind.InstanceMethod:
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadInvocationReceiver));
                break;
            case BoundReceiverKind.Absent:
            case BoundReceiverKind.ForbiddenStaticField:
                _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
                break;
            default:
                EmitLoadThis(); // Class phantom slot, including legacy BoundThis nodes.
                break;
        }
    }

    private void EmitBoundReceiver(BoundReceiver? receiver)
    {
        object? key = receiver == null ? "this" : receiver.Symbol is { } receiverSymbol ? SlotKey(receiverSymbol) : null;
        if (key != null && _boxSlots.TryGetValue(key, out int slot))
        {
            EmitLoadLocal(slot);
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadField, 0, 0, "v"));
        }
        else
        {
            EmitUnboxedReceiver(receiver);
        }
    }

    private void EmitOwnedReceiverBox(BoundReceiver? receiver)
    {
        if (receiver?.Symbol is not { IsCaptured: true } symbol)
            return;
        int slot = _tempCounter++;
        _currentBlock!.Instructions.Add(new Instruction(Opcode.NewObject, 0, 0, "$Box"));
        _currentBlock.Instructions.Add(new Instruction(Opcode.Dup));
        EmitUnboxedReceiver(receiver);
        _currentBlock.Instructions.Add(new Instruction(Opcode.StoreField, 0, 0, "v"));
        EmitStoreLocal(slot);
        _boxSlots[SlotKey(symbol)] = slot;
    }

    private void EmitSuperReceiver(BoundSuperExpression expression)
    {
        if (expression.IsLexicalReceiver)
            EmitBoundReceiver(expression.Receiver);
        else
            EmitLoadThis();
    }

    private void EmitLoadThis() =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadThis));

    private void EmitStoreLocal(LocalSymbol local) =>
        EmitStoreLocal(GetLocalIndex(local));

    private void EmitReturn() =>
        _currentBlock!.Instructions.Add(new Instruction(_currentFunction!.UsesGeneratorRegions ? Opcode.GReturn : Opcode.Return));

    private void EmitReturnVoid()
    {
        if (_currentFunction!.UsesGeneratorRegions)
        {
            _currentBlock!.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
            EmitReturn();
        }
        else
            _currentBlock!.Instructions.Add(new Instruction(Opcode.ReturnVoid));
    }

    private void EmitBranch(int targetLabel)
    {
        var function = _currentFunction!;
        var block = _currentBlock!;
        if (function.UsesGeneratorRegions)
        {
            var from = block.GeneratorOwner;
            var to = function.Blocks[targetLabel].GeneratorOwner;
            int exits = 0;
            for (; !ReferenceEquals(from, to); exits++)
                from = from is null
                    ? throw new InvalidOperationException("Branch cannot enter a generator region")
                    : from.Parent;
            if (exits > 0)
            {
                block.Instructions.Add(new Instruction(Opcode.GTransfer, targetLabel, exits));
                return;
            }
        }
        block.Instructions.Add(new Instruction(Opcode.Branch, targetLabel));
    }

    private void EmitBranchTrue(int targetLabel) =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.BranchTrue, targetLabel));

    private void EmitBranchFalse(int targetLabel) =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.BranchFalse, targetLabel));

    private void EmitNop() =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Nop));

    private void EmitAwait() =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Await));

    private void EmitThrow() =>
        _currentBlock!.Instructions.Add(new Instruction(Opcode.Throw));

    public static string GetModuleInitializerName(string moduleName) =>
        $"$module_init_{ToSafeName(moduleName)}";

    private static bool IsModuleGlobalSymbol(LocalSymbol local) =>
        local.IsModuleScoped && !string.IsNullOrWhiteSpace(local.ModuleName);

    private static string GetModuleGlobalKey(LocalSymbol local)
    {
        var moduleName = string.IsNullOrWhiteSpace(local.ModuleName) ? "module" : local.ModuleName!;
        var runtimeName = string.IsNullOrWhiteSpace(local.RuntimeName) ? local.Name : local.RuntimeName!;
        return $"{moduleName}::{runtimeName}";
    }

    private static string ToSafeName(string value)
    {
        var safe = new string(value.Select(ch =>
            char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_').ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "module" : safe;
    }

    private int GetLocalIndex(LocalSymbol local)
    {
        if (!_localMap.TryGetValue(SlotKey(local), out int index))
        {
            index = _tempCounter++;
            _localMap[SlotKey(local)] = index;
        }
        return index;
    }

    private int GetParameterIndex(ParameterSymbol param)
    {
        return _currentFunction!.Parameters.FindIndex(p => p.Name == param.Name);
    }

    private static Opcode InferBinaryOpcode(TsType type, TokenKind op)
    {
        if (type == TsType.Int32) return op switch
        {
            TokenKind.Plus => Opcode.Add_I32,
            TokenKind.Minus => Opcode.Sub_I32,
            TokenKind.Star => Opcode.Mul_I32,
            TokenKind.Slash => Opcode.Div_I32,
            TokenKind.Percent => Opcode.Mod_I32,
            TokenKind.DoubleEquals or TokenKind.TripleEquals => Opcode.CmpEq_I32,
            TokenKind.NotEquals or TokenKind.StrictNotEquals => Opcode.CmpNe_I32,
            TokenKind.LessThan => Opcode.CmpLt_I32,
            TokenKind.LessOrEqual => Opcode.CmpLe_I32,
            TokenKind.GreaterThan => Opcode.CmpGt_I32,
            TokenKind.GreaterOrEqual => Opcode.CmpGe_I32,
            TokenKind.Ampersand => Opcode.And_I32,
            TokenKind.Pipe => Opcode.Or_I32,
            TokenKind.Caret => Opcode.Xor_I32,
            TokenKind.ShiftLeft => Opcode.Shl_I32,
            TokenKind.ShiftRight => Opcode.Shr_I32,
            TokenKind.ShiftRightUnsigned => Opcode.Shr_U32,
            TokenKind.StarStar => Opcode.Pow_F64,
            _ => Opcode.Nop
        };

        if (type == TsType.Int64) return op switch
        {
            TokenKind.Plus => Opcode.Add_I64,
            TokenKind.Minus => Opcode.Sub_I64,
            TokenKind.Star => Opcode.Mul_I64,
            TokenKind.Slash => Opcode.Div_I64,
            TokenKind.Percent => Opcode.Mod_I64,
            TokenKind.DoubleEquals or TokenKind.TripleEquals => Opcode.CmpEq_I64,
            TokenKind.NotEquals or TokenKind.StrictNotEquals => Opcode.CmpNe_I64,
            TokenKind.LessThan => Opcode.CmpLt_I64,
            TokenKind.LessOrEqual => Opcode.CmpLe_I64,
            TokenKind.GreaterThan => Opcode.CmpGt_I64,
            TokenKind.GreaterOrEqual => Opcode.CmpGe_I64,
            TokenKind.Ampersand => Opcode.And_I64,
            TokenKind.Pipe => Opcode.Or_I64,
            TokenKind.Caret => Opcode.Xor_I64,
            TokenKind.ShiftLeft => Opcode.Shl_I64,
            TokenKind.ShiftRight => Opcode.Shr_I64,
            TokenKind.ShiftRightUnsigned => Opcode.Shr_U32,
            TokenKind.StarStar => Opcode.Pow_F64,
            _ => Opcode.Nop
        };

        if (type == TsType.UInt64 || type == TsType.BigInt) return op switch
        {
            TokenKind.Plus => Opcode.Add_U64,
            TokenKind.Minus => Opcode.Sub_U64,
            TokenKind.Star => Opcode.Mul_U64,
            TokenKind.Slash => Opcode.Div_U64,
            TokenKind.Percent => Opcode.Mod_U64,
            TokenKind.DoubleEquals or TokenKind.TripleEquals => Opcode.CmpEq_U64,
            TokenKind.NotEquals or TokenKind.StrictNotEquals => Opcode.CmpNe_U64,
            TokenKind.LessThan => Opcode.CmpLt_U64,
            TokenKind.LessOrEqual => Opcode.CmpLe_U64,
            TokenKind.GreaterThan => Opcode.CmpGt_U64,
            TokenKind.GreaterOrEqual => Opcode.CmpGe_U64,
            TokenKind.Ampersand => Opcode.And_U64,
            TokenKind.Pipe => Opcode.Or_U64,
            TokenKind.Caret => Opcode.Xor_U64,
            TokenKind.ShiftLeft => Opcode.Shl_U64,
            TokenKind.ShiftRight => Opcode.Shr_U64,
            TokenKind.ShiftRightUnsigned => Opcode.Shr_U32,
            TokenKind.StarStar => Opcode.Pow_F64,
            _ => Opcode.Nop
        };

        if (type == TsType.Float64 || type == TsType.Number) return op switch
        {
            TokenKind.Plus => Opcode.Add_F64,
            TokenKind.Minus => Opcode.Sub_F64,
            TokenKind.Star => Opcode.Mul_F64,
            TokenKind.Slash => Opcode.Div_F64,
            TokenKind.Percent => Opcode.Mod_F64,
            TokenKind.DoubleEquals or TokenKind.TripleEquals => Opcode.CmpEq_F64,
            TokenKind.NotEquals or TokenKind.StrictNotEquals => Opcode.CmpNe_F64,
            TokenKind.LessThan => Opcode.CmpLt_F64,
            TokenKind.LessOrEqual => Opcode.CmpLe_F64,
            TokenKind.GreaterThan => Opcode.CmpGt_F64,
            TokenKind.GreaterOrEqual => Opcode.CmpGe_F64,
            TokenKind.Ampersand => Opcode.And_I32,
            TokenKind.Pipe => Opcode.Or_I32,
            TokenKind.Caret => Opcode.Xor_I32,
            TokenKind.ShiftLeft => Opcode.Shl_I32,
            TokenKind.ShiftRight => Opcode.Shr_I32,
            TokenKind.ShiftRightUnsigned => Opcode.Shr_U32,
            TokenKind.StarStar => Opcode.Pow_F64,
            _ => Opcode.Nop
        };

        if (type == TsType.Float32) return op switch
        {
            TokenKind.Plus => Opcode.Add_F32,
            TokenKind.Minus => Opcode.Sub_F32,
            TokenKind.Star => Opcode.Mul_F32,
            TokenKind.Slash => Opcode.Div_F32,
            TokenKind.DoubleEquals or TokenKind.TripleEquals => Opcode.CmpEq_F32,
            TokenKind.NotEquals or TokenKind.StrictNotEquals => Opcode.CmpNe_F32,
            TokenKind.LessThan => Opcode.CmpLt_F32,
            TokenKind.LessOrEqual => Opcode.CmpLe_F32,
            TokenKind.GreaterThan => Opcode.CmpGt_F32,
            TokenKind.GreaterOrEqual => Opcode.CmpGe_F32,
            TokenKind.StarStar => Opcode.Pow_F64,
            _ => Opcode.Nop
        };

        if (type == TsType.Decimal) return op switch
        {
            TokenKind.Plus => Opcode.Add_Decimal,
            TokenKind.Minus => Opcode.Sub_Decimal,
            TokenKind.Star => Opcode.Mul_Decimal,
            TokenKind.Slash => Opcode.Div_Decimal,
            TokenKind.Percent => Opcode.Mod_Decimal,
            TokenKind.DoubleEquals or TokenKind.TripleEquals => Opcode.CmpEq_Decimal,
            TokenKind.NotEquals or TokenKind.StrictNotEquals => Opcode.CmpNe_Decimal,
            TokenKind.LessThan => Opcode.CmpLt_Decimal,
            TokenKind.LessOrEqual => Opcode.CmpLe_Decimal,
            TokenKind.GreaterThan => Opcode.CmpGt_Decimal,
            TokenKind.GreaterOrEqual => Opcode.CmpGe_Decimal,
            _ => Opcode.Nop
        };

        if (type == TsType.Bool) return op switch
        {
            TokenKind.AmpersandAmpersand => Opcode.And_Bool,
            TokenKind.PipePipe => Opcode.Or_Bool,
            TokenKind.DoubleEquals => Opcode.CmpEq_Any,
            TokenKind.NotEquals => Opcode.CmpNe_Any,
            TokenKind.TripleEquals => Opcode.CmpStrictEq_Any,
            TokenKind.StrictNotEquals => Opcode.CmpStrictNe_Any,
            _ => Opcode.Nop
        };

        if (type == TsType.String) return op switch
        {
            TokenKind.Plus => Opcode.ConcatString,
            TokenKind.DoubleEquals => Opcode.CmpEq_Any,
            TokenKind.NotEquals => Opcode.CmpNe_Any,
            TokenKind.TripleEquals => Opcode.CmpStrictEq_Any,
            TokenKind.StrictNotEquals => Opcode.CmpStrictNe_Any,
            _ => Opcode.Nop
        };

        // Reference-like and dynamic operands (nullable, objects, null, any)
        // still support equality via generic value comparison.
        return op switch
        {
            TokenKind.DoubleEquals => Opcode.CmpEq_Any,
            TokenKind.NotEquals => Opcode.CmpNe_Any,
            TokenKind.TripleEquals => Opcode.CmpStrictEq_Any,
            TokenKind.StrictNotEquals => Opcode.CmpStrictNe_Any,
            TokenKind.StarStar => Opcode.Pow_F64,
            _ => Opcode.Nop
        };
    }
}
