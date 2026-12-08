using TypeSharp.Semantics.Symbols;
using System.Numerics;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;

namespace TypeSharp.Semantics.Binder;

public sealed partial class Binder
{
    private readonly record struct CallParameter(string Name, TsType Type, bool IsOptional, bool IsRest = false);

    // Only Hosting's source compilation can supply its canonical unit identity.
    internal string? OrdinaryErrorModuleId { get; init; }
    // RT-12b: compile `extends Error` classes as ordinary classes over the builtin Error family
    // instead of through the GC-15 lane, and answer every instanceof with the general lineage test
    // instead of the GC-14 declared-class lane. Hosting retries a unit this way when the lane declines it.
    internal bool DisableErrorLane { get; init; }

    // True when the GC-15 lane accepted the shape of at least one Error subclass in the bound unit.
    internal bool BoundThroughErrorLane => _hasPreparedErrorOwner;

    private readonly Dictionary<string, TsClassType> _builtinErrorTypes = new(StringComparer.Ordinal);
    private bool _needsClassLineage;
    // Every instanceof of the unit with a resolved class operand; the ones the declared-class lane
    // does not take are answered by the lineage test, which needs the runtime tables.
    private readonly List<BoundBinaryExpression> _instanceofOperations = new();

    // The compiler-provided Error family: Error plus the subclasses that derive from it.
    internal static bool IsBuiltinErrorName(string name) => name is "Error" or "TypeError" or "RangeError" or
        "SyntaxError" or "URIError" or "EvalError" or "ReferenceError";

    private TsClassType BuiltinErrorType(string name)
    {
        if (_builtinErrorTypes.TryGetValue(name, out var existing))
            return existing;
        var type = new TsClassType(name) { IsBuiltinError = true };
        _builtinErrorTypes[name] = type;
        if (name == "Error")
        {
            type.Fields["message"] = new TsField("message", TsType.String);
            type.Fields["name"] = new TsField("name", TsType.String);
            type.Fields["stack"] = new TsField("stack", TsType.String);
            type.Fields["cause"] = new TsField("cause", TsType.Any);
            type.Methods["toString"] = new TsMethod("toString", TsType.String, []);
        }
        else
            type.BaseType = BuiltinErrorType("Error");
        type.Constructor = new TsMethod("constructor", TsType.Void, new List<TsParameter>
        {
            new("message", TsType.Any) { HasDefault = true },
            new("options", TsType.Any) { HasDefault = true }
        });
        return type;
    }

    private static TsMethod? InheritedConstructor(TsClassType? type)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = type; current != null && seen.Add(current); current = current.BaseType)
            if (current.Constructor != null) return current.Constructor;
        return null;
    }

    // RT-62: a class without its own constructor forwards its arguments to the base constructor
    // (`constructor(...base params) { super(...); <initializers> }`) when the base reaches the
    // builtin Error family (RT-12b) or any script ancestor declares a constructor.
    private static bool NeedsForwardingConstructor(TsClassType? baseType) =>
        baseType != null && (ReachesBuiltinError(baseType) || InheritedConstructor(baseType) != null);

    private static List<TsParameter> ForwardedParameters(TsMethod baseConstructor) =>
        baseConstructor.Parameters.Select(p => new TsParameter(p.Name, p.Type)
            { HasDefault = p.HasDefault, IsRest = p.IsRest }).ToList();

    // RT-62: registers the implicit constructor of every constructor-less class of the file before
    // any body is bound, so `new B(..)` and a derived class declared textually before its base see
    // the same constructor whatever the declaration order. Binding the class body later attaches the
    // real implicit constructor with the same parameters.
    private void PreDeclareImplicitConstructors(IEnumerable<SyntaxNode> declarations)
    {
        var declared = new Dictionary<TsClassType, ClassDeclarationSyntax>(ReferenceEqualityComparer.Instance);
        foreach (var cls in declarations.OfType<ClassDeclarationSyntax>())
            if (_classTypes.TryGetValue(cls.Name, out var type))
                declared[type] = cls;
        var done = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);

        void Resolve(TsClassType type)
        {
            if (!declared.TryGetValue(type, out var cls) || !done.Add(type)) return;
            if (cls.Members.Any(m => m is ConstructorDeclarationSyntax)) return;
            if (type.BaseType is { } baseType)
            {
                Resolve(baseType);
                if (ReachesBuiltinError(baseType)) return; // RT-12b lineage: unchanged.
                if (InheritedConstructor(baseType) is { } inherited)
                {
                    type.Constructor = new TsMethod("constructor", TsType.Void, ForwardedParameters(inherited));
                    return;
                }
            }
            if (cls.Members.Any(m => m is FieldDeclarationSyntax { Initializer: not null, IsStatic: false }))
                type.Constructor = new TsMethod("constructor", TsType.Void, new List<TsParameter>());
        }

        foreach (var type in declared.Keys.ToList())
            Resolve(type);
    }

    internal static bool ReachesBuiltinError(TsClassType? type)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = type; current != null && seen.Add(current); current = current.BaseType)
            if (current.IsBuiltinError) return true;
        return false;
    }
    private sealed class ErrorOwner(ClassDeclarationSyntax source, TsClassType type, int ordinal)
    {
        internal readonly ClassDeclarationSyntax Source = source;
        internal readonly TsClassType Type = type;
        internal readonly int Ordinal = ordinal;
        internal TsClassType? Base;
        internal ConstructorDeclarationSyntax? ConstructorSyntax;
        internal CallExpressionSyntax? InitializerSyntax;
        internal BoundConstructorDeclaration? Constructor;
        internal BoundClassDeclaration? Declaration;
        internal BoundCallExpression? BoundInitializerSite;
        internal BoundCallExpression? Initializer;
    }
    private readonly Dictionary<NamedTypeSyntax, ErrorOwner> _errorHeaders = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<TsClassType, ErrorOwner> _errorOwners = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ConstructorDeclarationSyntax, ErrorOwner> _errorConstructors = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CallExpressionSyntax, ErrorOwner> _errorInitializerSites = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TypeSyntax> _checkedErrorHeritage = new(ReferenceEqualityComparer.Instance);
    private readonly List<(TsClassType Owner, TypeSyntax Syntax, TsType Base, bool Known)> _errorHeritage = [];
    private readonly List<(ErrorOwner Owner, NamedTypeSyntax Syntax, BoundNewExpression Allocation, Symbol? Visible)> _errorAllocations = [];
    private readonly Stack<HashSet<string>> _errorPendingLexical = new();
    private HashSet<string> _errorModuleBindings = new(StringComparer.Ordinal);
    private HashSet<string> _errorOwnerConflicts = new(StringComparer.Ordinal);
    private bool _errorHeritageRelevant;
    private bool _hasPreparedErrorOwner;

    private void ErrorSubclass(string message, SyntaxNode site) =>
        _diagnostics.Error($"Error subclass: {message}", site.Range.Start, DiagnosticCode.TS2001);

    private static IEnumerable<SyntaxNode> ErrorSyntaxTree(SyntaxNode root)
    {
        yield return root;
        foreach (var child in root.GetChildren())
            foreach (var node in ErrorSyntaxTree(child))
                yield return node;
    }

    private static IEnumerable<string> ErrorPatternBindings(ExpressionSyntax pattern) => pattern switch
    {
        IdentifierExpressionSyntax id => [id.Name],
        AssignmentExpressionSyntax assignment => ErrorPatternBindings(assignment.Target),
        SpreadExpressionSyntax spread => ErrorPatternBindings(spread.Expression),
        ArrayLiteralExpressionSyntax array => array.Elements.SelectMany(ErrorPatternBindings),
        ObjectLiteralExpressionSyntax obj => obj.Properties.SelectMany(p => ErrorPatternBindings(p.Value)),
        _ => []
    };

    private static IEnumerable<string> ErrorDeclaredBindings(SyntaxNode statement) => statement switch
    {
        ClassDeclarationSyntax cls => [cls.Name],
        InterfaceDeclarationSyntax iface => [iface.Name],
        TypeAliasDeclarationSyntax alias => [alias.Name],
        EnumDeclarationSyntax en => [en.Name],
        FunctionDeclarationSyntax function => [function.Name],
        VariableDeclarationSyntax variable => [variable.Name],
        VariableDeclarationListSyntax list => list.Declarations.Select(v => v.Name),
        DestructuringVariableDeclarationSyntax { Pattern: { } pattern } => ErrorPatternBindings(pattern),
        DestructuringVariableDeclarationSyntax destructuring => destructuring.Elements.Select(e => e.Name),
        ImportDeclarationSyntax import => import.NamedImports.Select(n => n.Alias ?? n.Name)
            .Concat(import.DefaultImport is { } defaultName ? [defaultName] : []),
        LabelledStatementSyntax labelled => ErrorDeclaredBindings(labelled.Statement),
        _ => []
    };

    // This flag only controls eligibility for an immediate await operand.
    // SymbolScope can hide a value behind a type-only declaration. Do not
    // change its lookup, hoisting, or diagnostics to recover that value.
    private const string PromiseValueName = "Promise";
    private bool _hostHasPromiseValue;
    private bool _hasLexicalPromiseValue;
    private readonly FunctionSymbol _immediatePromiseResolveCallee =
        new("$immediate_promise_resolve", TsType.Any, default);

    private readonly struct PromiseValueMask : IDisposable
    {
        private readonly Binder _binder;
        private readonly bool _previous;

        public PromiseValueMask(Binder binder, bool present)
        {
            _binder = binder;
            _previous = binder._hasLexicalPromiseValue;
            binder._hasLexicalPromiseValue |= present;
        }

        public void Dispose() => _binder._hasLexicalPromiseValue = _previous;
    }

    private static bool IsPromiseValueSymbol(Symbol? symbol) =>
        symbol is not (null or InterfaceSymbol or TypeAliasSymbol or TypeParameterSymbol);

    // Inspect immediate scope ownership, not descendants. These four
    // transparent controls reuse the surrounding binder SymbolScope.
    private bool OwnsPromiseValue(SyntaxNode? statement) => statement switch
    {
        ClassDeclarationSyntax cls => cls.Name == PromiseValueName,
        EnumDeclarationSyntax en => en.Name == PromiseValueName,
        FunctionDeclarationSyntax function => function.Name == PromiseValueName,
        VariableDeclarationSyntax variable => variable.Name == PromiseValueName,
        VariableDeclarationListSyntax list => list.Declarations.Any(v => v.Name == PromiseValueName),
        DestructuringVariableDeclarationSyntax { Pattern: { } pattern } =>
            ErrorPatternBindings(pattern).Contains(PromiseValueName),
        DestructuringVariableDeclarationSyntax destructuring =>
            destructuring.Elements.Any(e => e.Name == PromiseValueName),
        ImportDeclarationSyntax import => OwnsImportedPromiseValue(import),
        LabelledStatementSyntax label => OwnsPromiseValue(label.Statement),
        IfStatementSyntax branch => OwnsPromiseValue(branch.ThenBranch) || OwnsPromiseValue(branch.ElseBranch),
        WhileStatementSyntax loop => OwnsPromiseValue(loop.Body),
        DoWhileStatementSyntax loop => OwnsPromiseValue(loop.Body),
        _ => false
    };

    private bool OwnsImportedPromiseValue(ImportDeclarationSyntax import)
    {
        if (import.IsTypeOnly)
            return false;
        _importedSymbols.TryGetValue(import.ModulePath, out var exports);
        bool IsValueOrUnresolved(string name) =>
            exports == null || !exports.TryGetValue(name, out var symbol) || IsPromiseValueSymbol(symbol);

        // A combined clause retains both specifiers even though BindImport
        // processes only the namespace. Classify each one independently.
        if (import.DefaultImport == PromiseValueName && IsValueOrUnresolved("default"))
            return true;
        if (import.IsWildcard)
            return import.NamedImports.FirstOrDefault()?.Alias == PromiseValueName;
        return import.NamedImports.Any(n => (n.Alias ?? n.Name) == PromiseValueName && IsValueOrUnresolved(n.Name));
    }

    private void SeedErrorOwners(SourceFileSyntax source)
    {
        _hasPreparedErrorOwner = false;
        _errorHeaders.Clear();
        _errorOwners.Clear();
        _errorConstructors.Clear();
        _errorInitializerSites.Clear();
        _checkedErrorHeritage.Clear();
        _errorHeritage.Clear();
        _errorAllocations.Clear();
        _errorPendingLexical.Clear();
        _errorModuleBindings.Clear();
        _errorOwnerConflicts.Clear();
        if (DisableErrorLane)
        {
            _errorHeritageRelevant = false;
            return;
        }
        var direct = source.Members.OfType<ClassDeclarationSyntax>().ToArray();
        _errorHeritageRelevant = direct.Any(cls => cls.BaseType is NamedTypeSyntax { Name: "Error" });
        if (!_errorHeritageRelevant)
            return;
        var counts = source.Members.SelectMany(ErrorDeclaredBindings)
            .GroupBy(name => name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        _errorModuleBindings = counts.Keys.ToHashSet(StringComparer.Ordinal);
        var classCounts = ErrorSyntaxTree(source).Select(node => node switch
            {
                ClassDeclarationSyntax cls => cls.Name,
                ClassExpressionSyntax cls => cls.Name,
                _ => null
            }).OfType<string>().GroupBy(name => name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        for (int ordinal = 0; ordinal < direct.Length; ordinal++)
        {
            var cls = direct[ordinal];
            if (cls.BaseType is not NamedTypeSyntax { Name: "Error" } named)
                continue;
            if (counts.GetValueOrDefault(cls.Name) != 1 || classCounts.GetValueOrDefault(cls.Name) != 1)
            {
                _errorOwnerConflicts.Add(cls.Name);
                continue;
            }
            var owner = new ErrorOwner(cls, _classTypes[cls.Name], ordinal);
            _errorHeaders.Add(named, owner);
            _errorOwners.Add(owner.Type, owner);
        }
    }

    private static bool IsOrdinaryErrorOwnerName(string name) =>
        !name.StartsWith("$class_expr_", StringComparison.Ordinal) &&
        name is not ("Unknown" or "$Box" or "Object" or "Error" or "RangeError" or "TypeError" or "URIError" or
            "Array" or "ReadonlyArray" or "ArrayBuffer" or "Uint8Array" or "Uint8ClampedArray" or
            "Map" or "Set" or "Date" or "RegExp" or "Promise" or "Function" or "Generator" or
            "Boolean" or "BigInt" or "Symbol" or "Math" or "Number" or "String" or "JSON" or
            "console" or "Console" or "List" or "TextEncoder" or "Record");

    private static bool IsOrdinaryErrorField(FieldDeclarationSyntax f) =>
        f.HasPlainFieldHeader && !f.IsStatic && !f.IsAbstract && !f.IsPrivateName &&
        f.Decorators.Count == 0 &&
        f.Name is not ("constructor" or "message" or "prototype" or "__proto__" or "hasInstance" or
            "Symbol.hasInstance" or "valueOf" or "toString");

    private static bool HasErrorConstructorReplacement(SyntaxNode node)
    {
        if (node is FunctionDeclarationSyntax or LambdaExpressionSyntax or ClassDeclarationSyntax or ClassExpressionSyntax)
            return false;
        return node is ReturnStatementSyntax { Value: not null } ||
            node.GetChildren().Any(HasErrorConstructorReplacement);
    }

    private bool ErrorLexicalShadow(string name) => _errorPendingLexical.Any(scope => scope.Contains(name));

    private TsType PrepareErrorHeritage(TsClassType ownerType, TypeSyntax syntax, TsType resolved, bool builtinErrorFallback)
    {
        if (DisableErrorLane)
            return resolved;
        if (_errorHeritageRelevant)
        {
            var shell = ErrorClassShell(resolved);
            bool known = builtinErrorFallback || shell != null &&
                (_classTypes.Values.Any(type => ReferenceEquals(type, shell)) ||
                 syntax is NamedTypeSyntax named && _symbolTable.Lookup(named.Name) is
                     ClassSymbol bound && ReferenceEquals(bound.ClassType, shell));
            _errorHeritage.Add((ownerType, syntax, resolved, known));
        }
        if (!builtinErrorFallback || syntax is not NamedTypeSyntax namedError)
            return resolved;

        if (!_errorHeaders.TryGetValue(namedError, out var owner) || !ReferenceEquals(owner.Type, ownerType))
        {
            if (_checkedErrorHeritage.Add(syntax) &&
                (_errorOwnerConflicts.Contains(ownerType.Name) || !_errorModuleBindings.Contains("Error")))
                ErrorSubclass("requires a unique direct ordinary class declaration", syntax);
            return resolved;
        }
        if (!_checkedErrorHeritage.Add(syntax))
            return owner.Base ?? resolved;
        if (_errorModuleBindings.Contains("Error") || ErrorLexicalShadow("Error") ||
            _symbolTable.Lookup("Error") != null)
        {
            ErrorSubclass("the built-in Error heritage is shadowed", syntax);
            return resolved;
        }
        var source = owner.Source;
        if (OrdinaryErrorModuleId == null)
        {
            ErrorSubclass("requires a canonical Hosting source compilation unit", source);
            return resolved;
        }
        if (!source.HasPlainErrorHeader || source.GenericParameters.Count != 0 || source.IsAbstract ||
            source.Decorators.Count != 0 || source.ImplementedInterfaces.Count != 0 || IsExported(source) ||
            !IsOrdinaryErrorOwnerName(source.Name))
        {
            ErrorSubclass("requires a nonexported ordinary class with a bare extends Error header", source);
            return resolved;
        }
        var constructors = source.Members.OfType<ConstructorDeclarationSyntax>().ToArray();
        if (constructors is not [var ctor] ||
            source.Members.Any(m => m is not ConstructorDeclarationSyntax &&
                (m is not FieldDeclarationSyntax f || !IsOrdinaryErrorField(f))) ||
            !ctor.HasPlainConstructorHeader || ctor.Decorators.Count != 0 ||
            ctor.Parameters.Count > 1 ||
            ctor.Parameters.Any(p => !p.HasPlainPrimitiveParameter ||
                p.TypeAnnotation is not PrimitiveTypeSyntax { TypeKeyword.Kind: TokenKind.StringKeyword }))
        {
            ErrorSubclass("requires one ordinary explicit constructor and only ordinary instance fields", source);
            return resolved;
        }
        if (ctor.Body is not BlockStatementSyntax { Statements: [var first, ..] } ||
            first is not ExpressionStatementSyntax
            {
                Expression: CallExpressionSyntax
                {
                    HasPlainSuperCall: true, WasParenthesized: false, IsNullConditional: false,
                    Callee: SuperExpressionSyntax { WasParenthesized: false },
                    Arguments: [var argument]
                } call
            } ||
            argument is not (IdentifierExpressionSyntax or LiteralExpressionSyntax
                { Token: { Kind: TokenKind.StringLiteral, Value: string, IsTemplateText: false } }) ||
            ErrorSyntaxTree(ctor.Body).OfType<SuperExpressionSyntax>().Count() != 1 ||
            HasErrorConstructorReplacement(ctor.Body))
        {
            ErrorSubclass("requires first direct super with one ordinary string literal or own string parameter", ctor);
            return resolved;
        }
        var shape = new TsClassType("Error");
        shape.Fields.Add("message", new TsField("message", TsType.String));
        owner.Base = shape;
        _hasPreparedErrorOwner = true;
        owner.ConstructorSyntax = ctor;
        owner.InitializerSyntax = call;
        _errorConstructors.Add(ctor, owner);
        _errorInitializerSites.Add(call, owner);
        return shape;
    }

    private static TsClassType? ErrorClassShell(TsType type) => type switch
    {
        TsClassType shell => shell,
        TsGenericType generic => ErrorClassShell(generic.Definition),
        _ => null
    };

    private static TsType? ErrorPrimitive(TypeSyntax? type) => type is PrimitiveTypeSyntax primitive
        ? primitive.TypeKeyword.Kind switch
        {
            TokenKind.StringKeyword => TsType.String,
            TokenKind.NumberKeyword => TsType.Number,
            TokenKind.BoolKeyword => TsType.Bool,
            TokenKind.VoidKeyword => TsType.Void,
            _ => null
        } : null;

    private IReadOnlyList<OrdinaryErrorConstruction> FinishErrorOwners(SourceFileSyntax source,
        Dictionary<FunctionDeclarationSyntax, FunctionSymbol>? directFunctions)
    {
        var owners = _errorHeaders.Values.Where(owner => owner.Base != null).ToArray();
        if (owners.Length == 0)
            return [];
        var pairs = new List<OrdinaryErrorConstruction>();

        var digest = OrdinaryErrorConstruction.Digest(OrdinaryErrorModuleId);
        bool IsPermittedExport(FunctionDeclarationSyntax function) =>
            IsExported(function) && !IsDefaultExport(function) && function.HasPlainPrimitiveExportHeader &&
            !function.IsAsync && !function.IsGenerator && !function.IsOverloadSignature &&
            ErrorPrimitive(function.ReturnType) is { } result &&
            directFunctions?.GetValueOrDefault(function) is { IsExported: true } bound &&
            ReferenceEquals(_exports.GetValueOrDefault(function.Name), bound) &&
            ReferenceEquals(bound.Type, result) && function.Parameters.Count == bound.Parameters.Count &&
            function.Parameters.Select((p, i) => p.HasPlainPrimitiveParameter &&
                ReferenceEquals(ErrorPrimitive(p.TypeAnnotation), bound.Parameters[i].Type)).All(valid => valid);

        bool ExportsSupported(SyntaxNode member)
        {
            if (member is ExportDeclarationSyntax)
                return false;
            if (member is VariableDeclarationSyntax v)
                return !v.IsExported;
            if (member is VariableDeclarationListSyntax list)
                return list.Declarations.All(v => !v.IsExported);
            if (member is not DeclarationSyntax declaration || !IsExported(declaration))
                return true;
            return declaration is FunctionDeclarationSyntax function && IsPermittedExport(function);
        }

        const string exportDiagnostic = "participating units can export only ordinary named primitive functions";
        bool invalidExportSite = false;
        foreach (var site in source.ParsedTopLevelExports)
        {
            // The map contains only actual direct members, keyed by exact AST identity.
            // A consumed prefix without a declaration cannot certify the fallback statement.
            if (site.Declaration is FunctionDeclarationSyntax function && IsPermittedExport(function))
                continue;
            _diagnostics.Error($"Error subclass: {exportDiagnostic}", site.Keyword, DiagnosticCode.TS2001);
            invalidExportSite = true;
        }
        if (!invalidExportSite && !source.Members.All(ExportsSupported))
            ErrorSubclass(exportDiagnostic, source);
        foreach (var (derived, syntax, resolved, known) in _errorHeritage)
        {
            if (owners.Any(owner => ReferenceEquals(owner.Source.BaseType, syntax)))
                continue;
            var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
            bool reachesOwner = false;
            for (var current = ErrorClassShell(resolved); current != null && seen.Add(current); current = current.BaseType)
                reachesOwner |= owners.Any(owner => ReferenceEquals(current, owner.Type));
            if (reachesOwner || !known || owners.Any(owner => ReferenceEquals(owner.Type, derived)))
                ErrorSubclass("unsupported descendant or unresolved heritage in participating source unit", syntax);
        }

        foreach (var owner in owners)
        {
            if (digest == null || owner.Declaration is not { } declaration ||
                owner.Constructor is not { } constructor || owner.Initializer is not { } initializer ||
                constructor.Receiver?.Symbol is not { IsCaptured: false } ||
                initializer.Arguments[0] is BoundVariableExpression { Symbol: ParameterSymbol { IsCaptured: true } } ||
                !ReferenceEquals(declaration.Symbol.ClassType, owner.Type) ||
                !ReferenceEquals(owner.Type.BaseType, owner.Base) ||
                !ReferenceEquals(_symbolTable.Lookup(owner.Source.Name), declaration.Symbol) ||
                _mathClasses.Values.Count(c => ReferenceEquals(c.Symbol.ClassType, owner.Type) ||
                    c.SourceName == owner.Source.Name) != 1)
            {
                ErrorSubclass("could not prove one source-local constructor and canonical unit", owner.Source);
                continue;
            }
            var pair = new OrdinaryErrorConstruction(OrdinaryErrorConstruction.KeyFor(digest, owner.Ordinal),
                declaration, constructor, initializer);
            declaration.OrdinaryErrorConstruction = constructor.OrdinaryErrorConstruction =
                initializer.OrdinaryErrorConstruction = pair;
            pairs.Add(pair);
        }

        foreach (var (owner, syntax, allocation, visible) in _errorAllocations)
        {
            if (owner.Base == null)
                continue;
            if (owner.Declaration?.OrdinaryErrorConstruction is { } pair &&
                ReferenceEquals(allocation.ConstructedType, owner.Type) &&
                (visible == null || ReferenceEquals(visible, pair.Owner.Symbol)))
                allocation.OrdinaryErrorConstruction = pair;
            else
                ErrorSubclass("allocation does not bind to the exact ordinary local class", syntax);
        }
        return pairs;
    }

    private readonly SymbolTable _symbolTable;
    private readonly DiagnosticBag _diagnostics;
    private ClassSymbol? _builtinNumberNamespace;
    private TsMethod? _builtinNumberParseInt;
    private TsMethod? _builtinNumberParseFloat;
    private ClassSymbol? _builtinArrayNamespace;
    private ClassSymbol? _builtinUint8ArrayClass;
    // `const` bindings whose initializer is the Uint8Array constructor or another member of this set. ClassValue
    // is not enough: it follows the textual order of assignments to mutable locals.
    private readonly HashSet<LocalSymbol> _uint8ConstructorAliases = new(ReferenceEqualityComparer.Instance);
    private FunctionSymbol? _builtinNumberConversion;
    private FunctionSymbol? _builtinBigInt;
    private FunctionSymbol? _builtinStringConversion;
    private ClassSymbol? _builtinDateClass;
    private ClassSymbol? _builtinUrlSearchParamsClass;
    // Value binding only; the shell has no source-visible method map or type entry.
    private readonly ClassSymbol _builtinObjectNamespace = new("<object-keys>", new TsClassType("Object"), default);
    private readonly HashSet<LocalSymbol> _objectNamespaceAliases = new(ReferenceEqualityComparer.Instance);
    private HashSet<VariableDeclarationSyntax>? _objectAliasesWithNamedExports;

    private readonly HashSet<TsMethod> _builtinDateLocalReaders = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<TsMethod> _builtinDateMutators = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, TsClassType> _classTypes = new();
    // Only the exact Record intrinsic needs to distinguish the type declaration
    // from named class expressions also present in the incumbent class table.
    private TsClassType? _moduleRecordClass;
    private readonly List<TsClassType?> _blockRecordClasses = new();
    // Classes for which a circular-inheritance diagnostic was already reported,
    // by object IDENTITY (TsType.Equals is by name: a default-comparer HashSet
    // would confuse distinct classes with the same name).
    private readonly HashSet<TsClassType> _classesWithCyclicBase =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, TsInterfaceType> _interfaceTypes = new();
    private readonly Dictionary<string, TsEnumType> _enumTypes = new();
    private readonly Dictionary<EnumSymbol, Dictionary<string, int>> _numericEnumMembers =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, TsType> _typeAliases = new();
    private readonly Dictionary<string, TypeAliasDeclarationSyntax> _typeAliasDeclarations = new();
    private readonly HashSet<string> _resolvingTypeAliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Symbol>> _importedSymbols = new();
    private readonly Dictionary<string, Symbol> _exports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Symbol> _moduleSymbols = new(StringComparer.Ordinal);
    private TsClassType? _currentClassType;
    private BoundReceiver? _currentReceiver;
    private int _receiverCounter;
    // Receivers of object-literal shorthand methods: `this` there is not bound to the literal yet.
    private readonly HashSet<BoundReceiver> _shorthandMethodReceivers = new();
    private readonly HashSet<InterfaceDeclarationSyntax> _resolvedInterfaceExtends = new();
    private static readonly BoundReceiver AbsentReceiver = new(BoundReceiverKind.Absent);
    private static readonly BoundReceiver ForbiddenStaticReceiver = new(BoundReceiverKind.ForbiddenStaticField);

    private BoundReceiver NewReceiver(BoundReceiverKind kind, TsType type, SourceRange range, int depth)
    {
        // The name is only a private IR closure key, never a symbol-table name.
        var symbol = new ParameterSymbol($"\uE000receiver:{_receiverCounter++}", type, range);
        _symbolFunctionDepth[symbol] = depth;
        return new BoundReceiver(kind, symbol);
    }

    private (BoundReceiver? Receiver, bool Constructor, bool StaticInitializer) EnterReceiver(BoundReceiver? receiver)
    {
        var previous = (_currentReceiver, _inConstructor, _inStaticInitializer);
        _currentReceiver = receiver;
        _inConstructor = false;
        _inStaticInitializer = false;
        return previous;
    }

    private void RestoreReceiver((BoundReceiver? Receiver, bool Constructor, bool StaticInitializer) previous) =>
        (_currentReceiver, _inConstructor, _inStaticInitializer) = previous;
    private TsType? _currentFunctionReturnType;
    private bool _currentFunctionHasExplicitInt64Return;
    private bool _currentFunctionIsAsync;
    private bool _currentFunctionIsGenerator;
    // RT-82: the declared `Generator<T>` / `Iterable<T>` / `IterableIterator<T>` / `Iterator<T>` annotation of the generator being bound.
    private TypeSyntax? _currentYieldAnnotation;
    private bool _inConstructor;
    // RT-97: the `super()` calls of the constructor body being bound, to place the field
    // initializers and parameter properties of a derived class.
    private ConstructorSupers? _constructorSupers;
    private sealed class ConstructorSupers(BoundReceiver receiver, int depth)
    {
        internal readonly BoundReceiver Receiver = receiver;
        internal readonly int Depth = depth;
        internal int Calls;
        internal SourceLocation? EarlyReturn;
    }
    // RT-97: the receivers `super.method(...)` may be called on, with their class; the two `super`
    // nodes the call being bound allows; and the method calls found.
    private readonly Dictionary<BoundReceiver, TsClassType> _superHomes = new(ReferenceEqualityComparer.Instance);
    private SuperExpressionSyntax? _superConstructorCall, _superMethodCall, _castSuperCall;
    // The class being declared, when its declaration has an `extends` clause.
    private TsClassType? _declaredSuperHome;
    private readonly List<SuperCallTarget> _superCalls = new();
    private bool _inStaticInitializer;
    private int _lambdaCounter;
    private int _forOfCounter;
    private int _loopDepth;
    private int _breakableDepth;
    private bool _bindingAssignmentTarget;
    private readonly Stack<(string Name, bool IsLoop)> _labels = new();
    private string _currentSourceFileName = "module";

    // Generic type parameters in scope, innermost last.
    private readonly List<Dictionary<string, TsTypeParameter>> _typeParameterScopes = new();
    private readonly List<Dictionary<string, TsType>> _typeValueScopes = new();
    private readonly List<(LocalSymbol Symbol, SourceLocation Location)> _readsOfNeverInitializedLocals = new();

    // Closure support: every LocalSymbol/ParameterSymbol records the function
    // nesting depth where it was declared; identifiers resolved from a deeper
    // function are captures and get boxed.
    private int _functionDepthValue;
    // Entering or leaving a function body also enters or leaves the RT-10
    // narrowing barrier (see Binder.Narrowing.cs).
    private int _functionDepth
    {
        get => _functionDepthValue;
        set
        {
            var previous = _functionDepthValue;
            _functionDepthValue = value;
            if (value > previous)
                EnterNarrowingBarrier();
            else if (value < previous)
                ExitNarrowingBarrier();
        }
    }
    private readonly Dictionary<Symbol, int> _symbolFunctionDepth = new();
    private readonly List<(int FunctionDepth, List<Symbol> Captured)> _captureCollectors = new();

    // RT-10: a narrowed member path is identified by its root (a symbol, or the
    // class of `this`) plus the member names below it, never by source text, so
    // a shadowing local or a nested class cannot inherit another path's type.
    private readonly record struct NarrowKey(object Root, string Path);

    private sealed record NullCheckNarrowing(
        Symbol? Symbol,
        NarrowKey? AccessPath,
        TsType OriginalType,
        TsType TrueType,
        TsType FalseType);

    private readonly record struct PathNarrowing(TsType Type, int FunctionDepth);

    private readonly Stack<Dictionary<NarrowKey, PathNarrowing>> _memberAccessNarrowingScopes = new();
    private static readonly object TopLevelThisRoot = new();
    private NarrowKey? _assignTargetKey;

    private void DefineWithDepth(Symbol symbol)
    {
        _symbolFunctionDepth[symbol] = _functionDepth;
        if (_functionDepth == 1 && _instanceofOwner is { HasSites: true } owner)
            owner.RecordStorage(symbol);
        if (symbol is LocalSymbol local && _functionDepth == 0)
        {
            local.IsModuleScoped = true;
            local.ModuleName = _currentSourceFileName;
            local.RuntimeName = local.Name;
        }
        _symbolTable.Define(symbol);
    }

    // Symbols resolved across a function boundary are captures: every
    // function between the use and the declaration must thread the box.
    private void RegisterPossibleCapture(Symbol symbol)
    {
        if (symbol is LocalSymbol { IsModuleScoped: true })
            return;
        if (symbol is not (LocalSymbol or ParameterSymbol))
            return;
        if (!_symbolFunctionDepth.TryGetValue(symbol, out int declaredDepth))
            return;
        if (declaredDepth >= _functionDepth || declaredDepth == 0 && _functionDepth == 0)
            return;

        foreach (var (collectorDepth, captured) in _captureCollectors)
        {
            if (collectorDepth > declaredDepth && !captured.Contains(symbol))
                captured.Add(symbol);
        }

        if (declaredDepth < _functionDepth)
        {
            switch (symbol)
            {
                case LocalSymbol local: local.IsCaptured = true; break;
                case ParameterSymbol param: param.IsCaptured = true; break;
            }
        }
    }

    private static readonly Dictionary<(string Owner, string Member), double> StaticNumericConstants = new()
    {
        [("Math", "PI")] = Math.PI,
        [("Math", "E")] = Math.E,
        [("Number", "MAX_SAFE_INTEGER")] = 9007199254740991d,
        [("Number", "MIN_SAFE_INTEGER")] = -9007199254740991d,
        [("Number", "MAX_VALUE")] = double.MaxValue,
        [("Number", "MIN_VALUE")] = double.Epsilon,
        [("Number", "EPSILON")] = 2.2204460492503131e-16,
        [("Number", "POSITIVE_INFINITY")] = double.PositiveInfinity,
        [("Number", "NEGATIVE_INFINITY")] = double.NegativeInfinity,
    };

    public DiagnosticBag Diagnostics => _diagnostics;
    public IReadOnlyDictionary<string, Symbol> Exports => _exports;
    public IReadOnlyDictionary<string, Symbol> ModuleSymbols => _moduleSymbols;

    public Binder()
    {
        _symbolTable = new SymbolTable();
        _diagnostics = new DiagnosticBag();
        RegisterBuiltins();
    }

    public void AddImportedSymbols(string moduleId, Dictionary<string, Symbol> symbols)
    {
        _importedSymbols[moduleId] = symbols;
    }

    public void AddGlobalSymbols(IReadOnlyDictionary<string, Symbol> symbols)
    {
        foreach (var symbol in symbols.Values)
        {
            _hostHasPromiseValue |= symbol.Name == PromiseValueName && IsPromiseValueSymbol(symbol);
            _symbolTable.Define(symbol);
        }
    }

    private void RegisterBuiltins()
    {
        var consoleType = new TsClassType("Console");
        consoleType.Methods["log"] = new TsMethod("log", TsType.Void, new List<TsParameter>
        {
            new("message", TsType.String)
        });
        _classTypes["Console"] = consoleType;

        // Builtin collection members are dynamically typed until reified
        // generics land; Any keeps argument validation from rejecting them.
        var listType = new TsClassType("List");
        listType.Methods["add"] = new TsMethod("add", TsType.Void, new List<TsParameter>
        {
            new("item", TsType.Any)
        });
        listType.Methods["firstOrNull"] = new TsMethod("firstOrNull", TsType.Any, new List<TsParameter>());
        _classTypes["List"] = listType;

        RegisterJsGlobals();
    }

    // Static JS-style globals (Math, Number, console) resolve as namespace
    // classes; their methods take flexible arity (empty parameter lists skip
    // argument-count validation) and execute as VM builtins.
    private void RegisterJsGlobals()
    {
        var math = new TsClassType("Math");
        foreach (var name in new[]
        {
            "abs", "floor", "ceil", "round", "trunc", "sqrt", "cbrt", "pow",
            "min", "max", "log", "log2", "log10", "exp", "sign", "sin", "cos", "fround", "clz32", "imul", "acos", "acosh", "asin", "asinh", "sinh", "cosh", "tan", "atan", "atan2", "atanh", "tanh", "random", "hypot"
        })
        {
            math.Methods[name] = new TsMethod(name, TsType.Number, new List<TsParameter>());
        }
        math.Fields["PI"] = new TsField("PI", TsType.Number);
        math.Fields["E"] = new TsField("E", TsType.Number);
        _classTypes["Math"] = math;
        _symbolTable.Define(new ClassSymbol("Math", math, default));

        var number = new TsClassType("Number");
        number.Methods["isInteger"] = new TsMethod("isInteger", TsType.Bool, new List<TsParameter>());
        number.Methods["isFinite"] = new TsMethod("isFinite", TsType.Bool, new List<TsParameter>());
        number.Methods["isNaN"] = new TsMethod("isNaN", TsType.Bool, new List<TsParameter>());
        number.Methods["isSafeInteger"] = new TsMethod("isSafeInteger", TsType.Bool, new List<TsParameter>());
        number.Methods["parseFloat"] = _builtinNumberParseFloat = new TsMethod("parseFloat", TsType.Number, new List<TsParameter>());
        number.Methods["parseInt"] = _builtinNumberParseInt = new TsMethod("parseInt", TsType.Number, new List<TsParameter>());
        foreach (var constant in new[]
        {
            "MAX_SAFE_INTEGER", "MIN_SAFE_INTEGER", "MAX_VALUE", "MIN_VALUE",
            "EPSILON", "POSITIVE_INFINITY", "NEGATIVE_INFINITY"
        })
        {
            number.Fields[constant] = new TsField(constant, TsType.Number);
        }
        _classTypes["Number"] = number;
        var numberNamespace = new ClassSymbol("Number", number, default);
        _symbolTable.Define(numberNamespace);
        _builtinNumberNamespace = numberNamespace;

        var consoleGlobal = new TsClassType("console");
        consoleGlobal.Methods["log"] = new TsMethod("log", TsType.Void, new List<TsParameter>());
        consoleGlobal.Methods["error"] = new TsMethod("error", TsType.Void, new List<TsParameter>());
        consoleGlobal.Methods["warn"] = new TsMethod("warn", TsType.Void, new List<TsParameter>());
        _classTypes["console"] = consoleGlobal;
        _symbolTable.Define(new ClassSymbol("console", consoleGlobal, default));

        var arrayGlobal = new TsClassType("Array");
        arrayGlobal.Methods["from"] = new TsMethod("from", new TsArrayType(TsType.Any), new List<TsParameter>());
        arrayGlobal.Methods["of"] = new TsMethod("of", new TsArrayType(TsType.Any), new List<TsParameter>());
        arrayGlobal.Methods["isArray"] = new TsMethod("isArray", TsType.Bool, new List<TsParameter>());
        _classTypes["Array"] = arrayGlobal;
        var arrayNamespace = new ClassSymbol("Array", arrayGlobal, default);
        _builtinArrayNamespace = arrayNamespace;
        _symbolTable.Define(arrayNamespace);

        var uint8ArrayGlobal = new TsClassType("Uint8Array");
        uint8ArrayGlobal.Fields["length"] = new TsField("length", TsType.Number) { IsReadonly = true };
        uint8ArrayGlobal.Fields["byteLength"] = new TsField("byteLength", TsType.Number) { IsReadonly = true };
        uint8ArrayGlobal.Methods["slice"] = new TsMethod("slice", uint8ArrayGlobal, new List<TsParameter>());
        uint8ArrayGlobal.Methods["subarray"] = new TsMethod("subarray", uint8ArrayGlobal, new List<TsParameter>());
        uint8ArrayGlobal.Methods["set"] = new TsMethod("set", TsType.Void, new List<TsParameter>());
        uint8ArrayGlobal.Methods["reverse"] = new TsMethod("reverse", uint8ArrayGlobal, new List<TsParameter>());
        uint8ArrayGlobal.Methods["toReversed"] = new TsMethod("toReversed", uint8ArrayGlobal, new List<TsParameter>());
        var optionalPosition = new TsUnionType([TsType.Number, TsType.Undefined]);
        TsParameter RequiredNumber(string name) => new(name, TsType.Number);
        TsParameter OptionalPosition(string name) => new(name, optionalPosition) { HasDefault = true };
        uint8ArrayGlobal.Methods["at"] = new TsMethod("at", optionalPosition, [RequiredNumber("index")]);
        uint8ArrayGlobal.Methods["includes"] = new TsMethod("includes", TsType.Bool,
            [RequiredNumber("searchElement"), OptionalPosition("fromIndex")]);
        uint8ArrayGlobal.Methods["indexOf"] = new TsMethod("indexOf", TsType.Number,
            [RequiredNumber("searchElement"), OptionalPosition("fromIndex")]);
        uint8ArrayGlobal.Methods["lastIndexOf"] = new TsMethod("lastIndexOf", TsType.Number,
            [RequiredNumber("searchElement"), OptionalPosition("fromIndex")]);
        uint8ArrayGlobal.Methods["fill"] = new TsMethod("fill", uint8ArrayGlobal,
            [RequiredNumber("value"), OptionalPosition("start"), OptionalPosition("end")]);
        uint8ArrayGlobal.Methods["copyWithin"] = new TsMethod("copyWithin", uint8ArrayGlobal,
            [RequiredNumber("target"), RequiredNumber("start"), OptionalPosition("end")]);
        uint8ArrayGlobal.Methods["with"] = new TsMethod("with", uint8ArrayGlobal,
            [RequiredNumber("index"), RequiredNumber("value")]);
        _nativeTextEncode = new MethodSymbol("encode", uint8ArrayGlobal, default);
        _nativeTextEncode.Parameters.Add(new ParameterSymbol("input", TsType.String, default) { HasDefault = true });
        _classTypes["Uint8Array"] = uint8ArrayGlobal;
        _builtinUint8ArrayClass = new ClassSymbol("Uint8Array", uint8ArrayGlobal, default);
        _symbolTable.Define(_builtinUint8ArrayClass);

        var arrayBufferGlobal = new TsClassType("ArrayBuffer");
        _classTypes["ArrayBuffer"] = arrayBufferGlobal;
        _symbolTable.Define(new ClassSymbol("ArrayBuffer", arrayBufferGlobal, default));

        var dateGlobal = new TsClassType("Date");
        dateGlobal.Methods["getTime"] = new TsMethod("getTime", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["valueOf"] = new TsMethod("valueOf", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["toISOString"] = new TsMethod("toISOString", TsType.String, new List<TsParameter>());
        dateGlobal.Methods["getUTCFullYear"] = new TsMethod("getUTCFullYear", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["getUTCMonth"] = new TsMethod("getUTCMonth", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["getUTCDate"] = new TsMethod("getUTCDate", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["getUTCDay"] = new TsMethod("getUTCDay", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["getUTCHours"] = new TsMethod("getUTCHours", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["getUTCMinutes"] = new TsMethod("getUTCMinutes", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["getUTCSeconds"] = new TsMethod("getUTCSeconds", TsType.Number, new List<TsParameter>());
        dateGlobal.Methods["getUTCMilliseconds"] = new TsMethod("getUTCMilliseconds", TsType.Number, new List<TsParameter>());
        foreach (string name in new[] { "getFullYear", "getMonth", "getDate", "getDay", "getHours",
            "getMinutes", "getSeconds", "getMilliseconds", "getTimezoneOffset" })
            _builtinDateLocalReaders.Add(dateGlobal.Methods[name] = new TsMethod(name, TsType.Number, []));
        dateGlobal.Methods["setTime"] = new TsMethod("setTime", TsType.Number,
            [RequiredNumber("time")]);
        dateGlobal.Methods["setUTCFullYear"] = new TsMethod("setUTCFullYear", TsType.Number,
            [RequiredNumber("year"), OptionalPosition("month"), OptionalPosition("date")]);
        dateGlobal.Methods["setUTCMonth"] = new TsMethod("setUTCMonth", TsType.Number,
            [RequiredNumber("month"), OptionalPosition("date")]);
        dateGlobal.Methods["setUTCDate"] = new TsMethod("setUTCDate", TsType.Number,
            [RequiredNumber("date")]);
        dateGlobal.Methods["setUTCHours"] = new TsMethod("setUTCHours", TsType.Number,
            [RequiredNumber("hour"), OptionalPosition("min"), OptionalPosition("sec"), OptionalPosition("ms")]);
        dateGlobal.Methods["setUTCMinutes"] = new TsMethod("setUTCMinutes", TsType.Number,
            [RequiredNumber("min"), OptionalPosition("sec"), OptionalPosition("ms")]);
        dateGlobal.Methods["setUTCSeconds"] = new TsMethod("setUTCSeconds", TsType.Number,
            [RequiredNumber("sec"), OptionalPosition("ms")]);
        dateGlobal.Methods["setUTCMilliseconds"] = new TsMethod("setUTCMilliseconds", TsType.Number,
            [RequiredNumber("ms")]);
        dateGlobal.Methods["setFullYear"] = new TsMethod("setFullYear", TsType.Number,
            [RequiredNumber("year"), OptionalPosition("month"), OptionalPosition("date")]);
        dateGlobal.Methods["setMonth"] = new TsMethod("setMonth", TsType.Number,
            [RequiredNumber("month"), OptionalPosition("date")]);
        dateGlobal.Methods["setDate"] = new TsMethod("setDate", TsType.Number,
            [RequiredNumber("date")]);
        dateGlobal.Methods["setHours"] = new TsMethod("setHours", TsType.Number,
            [RequiredNumber("hour"), OptionalPosition("min"), OptionalPosition("sec"), OptionalPosition("ms")]);
        dateGlobal.Methods["setMinutes"] = new TsMethod("setMinutes", TsType.Number,
            [RequiredNumber("min"), OptionalPosition("sec"), OptionalPosition("ms")]);
        dateGlobal.Methods["setSeconds"] = new TsMethod("setSeconds", TsType.Number,
            [RequiredNumber("sec"), OptionalPosition("ms")]);
        dateGlobal.Methods["setMilliseconds"] = new TsMethod("setMilliseconds", TsType.Number,
            [RequiredNumber("ms")]);
        // These declarations, not a possibly shared same-name type shell,
        // identify a bound native mutator.
        foreach (string name in new[] { "setTime", "setUTCFullYear", "setUTCMonth", "setUTCDate",
            "setUTCHours", "setUTCMinutes", "setUTCSeconds", "setUTCMilliseconds",
            "setFullYear", "setMonth", "setDate", "setHours", "setMinutes", "setSeconds", "setMilliseconds" })
            _builtinDateMutators.Add(dateGlobal.Methods[name]);
        _classTypes["Date"] = dateGlobal;
        var dateConstructor = new ClassSymbol("Date", dateGlobal, default);
        _builtinDateClass = dateConstructor;
        _symbolTable.Define(dateConstructor);

        DefineBuiltinUrlSearchParams();

        var jsonGlobal = new TsClassType("JSON");
        jsonGlobal.Methods["stringify"] = new TsMethod("stringify", TsType.String, new List<TsParameter>());
        jsonGlobal.Methods["parse"] = new TsMethod("parse", TsType.Any, new List<TsParameter>());
        _classTypes["JSON"] = jsonGlobal;
        _symbolTable.Define(new ClassSymbol("JSON", jsonGlobal, default));

        DefineGlobalFunction("parseInt", TsType.Number);
        DefineGlobalFunction("parseFloat", TsType.Number);
        DefineGlobalFunction("isNaN", TsType.Bool);
        DefineGlobalFunction("isFinite", TsType.Bool);
        foreach (var uriName in new[] { "encodeURIComponent", "decodeURIComponent", "encodeURI", "decodeURI" })
            DefineGlobalFunction(uriName, TsType.String).TargetName = "$uri::" + uriName;
        _builtinStringConversion = DefineGlobalFunction("String", TsType.String);
        _builtinNumberConversion = DefineGlobalFunction("Number", TsType.Number);
        DefineGlobalFunction("Boolean", TsType.Bool);
        _builtinBigInt = DefineGlobalFunction("BigInt", TsType.BigInt);
    }

    // URLSearchParams: ordinary nominal class type whose members are native kernels
    // (state lives in a hidden slot of the TsObject, like Date). Parameters are
    // dynamic (any); the runtime applies ToString.
    private void DefineBuiltinUrlSearchParams()
    {
        var type = new TsClassType("URLSearchParams");
        TsParameter P(string name, bool optional = false) => new(name, TsType.Any) { HasDefault = optional };
        var strings = new TsArrayType(TsType.String);
        type.Constructor = new TsMethod("constructor", TsType.Void, [P("init", optional: true)]);
        type.Methods["append"] = new TsMethod("append", TsType.Void, [P("name"), P("value")]);
        type.Methods["delete"] = new TsMethod("delete", TsType.Void, [P("name"), P("value", optional: true)]);
        type.Methods["get"] = new TsMethod("get", new TsNullableType(TsType.String), [P("name")]);
        type.Methods["getAll"] = new TsMethod("getAll", strings, [P("name")]);
        type.Methods["has"] = new TsMethod("has", TsType.Bool, [P("name"), P("value", optional: true)]);
        type.Methods["set"] = new TsMethod("set", TsType.Void, [P("name"), P("value")]);
        type.Methods["sort"] = new TsMethod("sort", TsType.Void, []);
        type.Methods["toString"] = new TsMethod("toString", TsType.String, []);
        type.Methods["forEach"] = new TsMethod("forEach", TsType.Void, [P("callback")]);
        type.Methods["keys"] = new TsMethod("keys", strings, []);
        type.Methods["values"] = new TsMethod("values", strings, []);
        type.Methods["entries"] = new TsMethod("entries", new TsArrayType(strings), []);
        foreach (var method in type.Methods.Values) method.RuntimeName = "<native>" + method.Name;
        type.Properties["size"] = new TsProperty("size", TsType.Number) { IsReadonly = true };
        _classTypes["URLSearchParams"] = type;
        _builtinUrlSearchParamsClass = new ClassSymbol("URLSearchParams", type, default);
        _symbolTable.Define(_builtinUrlSearchParamsClass);
    }

    private FunctionSymbol DefineGlobalFunction(string name, TsType returnType)
    {
        var function = new FunctionSymbol(name, returnType, default)
        {
            HasDynamicSignature = true
        };
        _symbolTable.Define(function);
        return function;
    }

    // Each registration is for the exact currently defined lexical symbol, including
    // colliding declarations and class expressions that later lifting may hide.
    private readonly List<(BoundNewExpression Allocation, TsClassType Type)> _uint8LengthAllocations = new();

    private void FinalizeUint8LengthDeclarations()
    {
        if (_uint8LengthAllocations.Count == 0) return;
        var declarations = _mathClasses.Values.Select(c => c.Declaration).OfType<BoundClassDeclaration>().ToArray();
        var owners = declarations.GroupBy(d => d.Symbol.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var types = new Dictionary<TsClassType, BoundClassDeclaration?>(ReferenceEqualityComparer.Instance);
        foreach (var declaration in declarations)
        {
            if (!declaration.IsUint8LengthOrdinaryClass || owners[declaration.Symbol.Name] != 1) continue;
            if (!types.TryAdd(declaration.Symbol.ClassType, declaration)) types[declaration.Symbol.ClassType] = null;
        }

        foreach (var declaration in declarations)
            if (declaration.Uint8LengthBaseType is { } baseType)
                declaration.Uint8LengthBaseDeclaration = types.GetValueOrDefault(baseType);
        foreach (var (allocation, type) in _uint8LengthAllocations)
            allocation.Uint8LengthDeclaration = types.GetValueOrDefault(type);
    }

    // Select by the ordinary local type shell, not by an alias, an imported
    // symbol, a local value homonym, or a newly manufactured TsClassType.
    private bool IsUint8LengthLocalClass(NamedTypeSyntax spelling, TsClassType shell)
    {
        if (spelling.Name != shell.Name || spelling.TypeArguments.Count != 0 ||
            spelling.Name.Contains('.') || _typeAliases.ContainsKey(spelling.Name) ||
            _typeAliasDeclarations.ContainsKey(spelling.Name) ||
            !_classTypes.TryGetValue(spelling.Name, out var declared) || !ReferenceEquals(declared, shell))
            return false;
        var nearest = _symbolTable.Lookup(spelling.Name);
        return nearest == null || nearest is ClassSymbol symbol &&
            ReferenceEquals(symbol.ClassType, shell) && _mathClasses.ContainsKey(symbol);
    }

    private sealed record MathClassCandidate(ClassSymbol Symbol, string SourceName, bool IsOrdinary)
    {
        internal BoundClassDeclaration? Declaration { get; set; }
    }

    private readonly Dictionary<ClassSymbol, MathClassCandidate> _mathClasses = new(ReferenceEqualityComparer.Instance);

    private readonly List<BoundTaggedReference> _taggedReferences = new();
    private readonly Dictionary<LocalSymbol, BoundVariableDeclaration> _taggedLocals = new(ReferenceEqualityComparer.Instance);

    // The nominated declaration and the live object are separate. Here we
    // record only genuine bound allocation nodes, not a claim about mutable
    // slots. At runtime an allocation made anywhere else cannot use this proof.
    private void FinalizeTaggedReferences(List<BoundNode> members)
    {
        if (_taggedReferences.Count == 0) return;
        var globals = new Dictionary<LocalSymbol, BoundVariableDeclaration>(ReferenceEqualityComparer.Instance);
        var functions = new Dictionary<FunctionSymbol, BoundFunctionDeclaration>(ReferenceEqualityComparer.Instance);
        var classes = new Dictionary<ClassSymbol, BoundClassDeclaration>(ReferenceEqualityComparer.Instance);
        foreach (var member in members)
        {
            if (member is BoundVariableDeclaration global)
                globals.TryAdd(global.Symbol, global);
            if (member is BoundFunctionDeclaration { IsOrdinaryFactoryDeclaration: true } function)
                functions.TryAdd(function.Symbol, function);
            if (member is BoundClassDeclaration cls)
                classes.TryAdd(cls.Symbol, cls);
        }

        foreach (var reference in _taggedReferences)
        {
            BoundNewExpression? allocation = reference.Receiver switch
            {
                BoundNewExpression direct => direct,
                BoundVariableExpression { Symbol: LocalSymbol local } =>
                    _taggedLocals.GetValueOrDefault(local)?.Initializer as BoundNewExpression,
                BoundCallExpression { IsDirectIdentifierCall: true, Callee: BoundVariableExpression { Symbol: FunctionSymbol symbol } }
                    when functions.TryGetValue(symbol, out var fn) => FactoryAllocation(fn),
                _ => null
            };
            if (allocation?.TaggedDeclaredAllocation is not { } owner || owner.ClassType.TypeParameters.Count != 0 ||
                !classes.TryGetValue(owner, out var declaration))
                continue;
            var eligible = new List<BoundNode>();
            foreach (var member in declaration.Members)
            {
                if (member is BoundMethodDeclaration { Symbol: { IsStatic: false, IsPrivateName: false, HasManagedBody: true } } method &&
                    reference.Index != null && method.Symbol.TypeParameters.Count == 0)
                    eligible.Add(method);
                if (member is BoundAccessorDeclaration { IsGetter: true, Symbol: { IsStatic: false, IsPrivateName: false } } getter &&
                    (reference.Index != null || reference.Name == getter.Symbol.Name))
                    eligible.Add(getter);
            }
            if (eligible.Count == 0) continue;
            reference.Allocation = allocation;
            reference.Class = declaration;
            reference.Members = eligible;
        }

        BoundNewExpression? FactoryAllocation(BoundFunctionDeclaration fn)
        {
            if (fn.Body is not BoundBlockStatement block || block.Statements.Count == 0 ||
                block.Statements[^1] is not BoundReturnStatement terminal ||
                block.Statements.Take(block.Statements.Count - 1).Any(statement => statement is not BoundExpressionStatement))
                return null;
            if (terminal.Value is BoundNewExpression fresh) return fresh;
            return terminal.Value is BoundVariableExpression { Symbol: LocalSymbol local } &&
                globals.TryGetValue(local, out var global) && global.IsLet &&
                _taggedLocals.ContainsKey(local)
                ? global.Initializer as BoundNewExpression : null;
        }
    }

    private sealed class InstanceofOwner
    {
        private readonly Dictionary<BinaryExpressionSyntax, int> _sites = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<VariableDeclarationSyntax, int> _directDeclarations = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, HashSet<Symbol>> _storage = new(StringComparer.Ordinal);

        internal InstanceofOwner(FunctionDeclarationSyntax function)
        {
            if (function.Body is not BlockStatementSyntax body) return;
            for (int i = 0; i < body.Statements.Count; i++)
            {
                var statement = body.Statements[i];
                if (statement is VariableDeclarationSyntax declaration && !_directDeclarations.TryAdd(declaration, i))
                    _directDeclarations[declaration] = -1;
                Visit(statement, i);
            }
        }

        private void Visit(SyntaxNode node, int ordinal)
        {
            if (node is LambdaExpressionSyntax or FunctionDeclarationSyntax or ClassDeclarationSyntax or ClassExpressionSyntax)
                return;
            if (node is BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.InstanceofKeyword } operation &&
                !_sites.TryAdd(operation, ordinal))
                _sites[operation] = -1;
            foreach (var child in node.GetChildren()) Visit(child, ordinal);
        }

        internal bool HasSites => _sites.Count != 0;
        internal int SiteOrdinal(BinaryExpressionSyntax site) => _sites.GetValueOrDefault(site, -1);
        internal bool InitializedBefore(VariableDeclarationSyntax declaration, int siteOrdinal) =>
            _directDeclarations.TryGetValue(declaration, out int ordinal) && ordinal >= 0 && ordinal < siteOrdinal;

        internal void RecordStorage(Symbol symbol)
        {
            if (!_storage.TryGetValue(symbol.Name, out var symbols))
                _storage.Add(symbol.Name, symbols = new(ReferenceEqualityComparer.Instance));
            symbols.Add(symbol);
        }

        internal bool HasUniqueStorage(LocalSymbol carrier) =>
            !carrier.IsCaptured && !carrier.IsModuleScoped &&
            _storage.TryGetValue(carrier.Name, out var symbols) && symbols.Count == 1 && symbols.Contains(carrier);
    }

    private sealed record InstanceofConstOrigin(InstanceofOwner Owner, LocalSymbol Carrier,
        VariableDeclarationSyntax Declaration, BoundNewExpression Allocation);

    private InstanceofOwner? _instanceofOwner;
    private readonly Dictionary<ClassSymbol, ClassDeclarationSyntax> _instanceofClasses = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<LocalSymbol, InstanceofConstOrigin> _instanceofConstOrigins = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<BoundNewExpression> _writtenInstanceofOrigins = new(ReferenceEqualityComparer.Instance);
    private readonly List<(BinaryExpressionSyntax Syntax, BoundBinaryExpression Operation,
        ClassSymbol LeftClass, BoundNewExpression Allocation, ClassSymbol RightClass, InstanceofConstOrigin? Origin)> _instanceofSites = new();

    private void RecordInstanceofOriginWrite(BoundNode target)
    {
        if (target is BoundVariableExpression { Symbol: LocalSymbol local } &&
            _instanceofConstOrigins.TryGetValue(local, out var origin))
            _writtenInstanceofOrigins.Add(origin.Allocation);
    }

    private BoundBinaryExpression BindDeclaredInstanceof(BinaryExpressionSyntax site)
    {
        var left = BindExpression(site.Left);
        var operation = new BoundBinaryExpression(left, TokenKind.InstanceofKeyword,
            new BoundLiteralExpression(null, TsType.Void), TsType.Bool);
        var origin = site.Left is IdentifierExpressionSyntax &&
            left is BoundVariableExpression { Symbol: LocalSymbol local }
            ? _instanceofConstOrigins.GetValueOrDefault(local) : null;
        var allocation = site.Left is NewExpressionSyntax ? left as BoundNewExpression : origin?.Allocation;
        // RT-12c: the general lineage test is always available; the GC-14 declared-class lane is
        // only chosen when every one of its proofs holds (see FinalizeDeclaredInstanceof).
        if (!TryResolveInstanceofTarget(site.Right, site.OperatorToken.Location, out var targetClass, out var targetBuiltin))
            return operation;
        operation.InstanceofClass = targetClass;
        operation.InstanceofBuiltin = targetBuiltin;
        _instanceofOperations.Add(operation);
        int ordinal = _instanceofOwner?.SiteOrdinal(site) ?? -1;
        if (_functionDepth != 1 || _instanceofOwner is not { } owner || ordinal < 0)
            return operation;
        if (origin != null && (!ReferenceEquals(origin.Owner, owner) || !owner.InitializedBefore(origin.Declaration, ordinal)))
            return operation;
        if (allocation?.MathDeclaredAllocation is not { } leftClass ||
            site.Right is not IdentifierExpressionSyntax name ||
            _symbolTable.Lookup(name.Name) is not ClassSymbol rightClass ||
            !_instanceofClasses.ContainsKey(leftClass) || !_instanceofClasses.ContainsKey(rightClass) ||
            LookupTypeParameter(name.Name) != null ||
            _typeValueScopes.Any(scope => scope.TryGetValue(name.Name, out var shadow) &&
                !ReferenceEquals(shadow, rightClass.ClassType)))
        {
            return operation;
        }
        _instanceofSites.Add((site, operation, leftClass, allocation, rightClass, origin));
        return operation;
    }

    // A class declared in this module, or imported (also under an alias), never a builtin shell.
    private bool IsUserClassSymbol(ClassSymbol symbol) =>
        !symbol.Name.StartsWith("$class_expr_", StringComparison.Ordinal) &&
        !ReferenceEquals(symbol, _builtinObjectNamespace) && !ReferenceEquals(symbol, _builtinNumberNamespace) &&
        !ReferenceEquals(symbol, _builtinArrayNamespace) && !ReferenceEquals(symbol, _builtinDateClass) &&
        !ReferenceEquals(symbol, _builtinUrlSearchParamsClass) && !symbol.ClassType.IsBuiltinError &&
        (_mathClasses.ContainsKey(symbol) ||
            _classTypes.TryGetValue(symbol.Name, out var known) && ReferenceEquals(known, symbol.ClassType));

    // RT-12c: the right operand of `instanceof`: a class declared in this module or imported by
    // name (also through an alias or a const holding a class), or an unshadowed builtin Error type.
    private bool TryResolveInstanceofTarget(ExpressionSyntax right, SourceLocation at, out ClassSymbol? target, out string? builtin)
    {
        target = null;
        builtin = null;
        const string unsupported = "instanceof requires a class on the right-hand side: a class declared or imported by name, or Error, TypeError, RangeError, SyntaxError, URIError";
        if (right is not IdentifierExpressionSyntax name)
        {
            _diagnostics.Error(unsupported, at);
            return false;
        }
        var symbol = _symbolTable.Lookup(name.Name);
        if (symbol is LocalSymbol { IsConst: true, ClassValue: { } classValue })
            symbol = classValue;
        if (symbol is ClassSymbol declared && IsUserClassSymbol(declared))
        {
            target = declared;
            return true;
        }
        if (symbol == null && IsBuiltinErrorName(name.Name) && !_classTypes.ContainsKey(name.Name) &&
            !_interfaceTypes.ContainsKey(name.Name) && !_enumTypes.ContainsKey(name.Name) &&
            !_typeAliases.ContainsKey(name.Name) && !_typeAliasDeclarations.ContainsKey(name.Name) &&
            LookupTypeParameter(name.Name) == null &&
            !_typeValueScopes.Any(scope => scope.ContainsKey(name.Name)))
        {
            builtin = name.Name;
            return true;
        }
        if (name.Name is "Array" or "Map" or "Set" or "Date" or "Object" or "RegExp" or "Promise" or "Function" or "Number" or
            "String" or "Boolean" or "Symbol" or "BigInt" or "Uint8Array")
            _diagnostics.Error($"instanceof {name.Name} is not supported yet: only classes and the Error family can be tested", at);
        else
            _diagnostics.Error(unsupported, at);
        return false;
    }

    private ClassSymbol[] FinalizeDeclaredInstanceof(SourceFileSyntax source, HashSet<string>? namedExports,
        IReadOnlySet<ClassSymbol> mathHooks)
    {
        // DisableErrorLane (RT-12 differential tests, and the ordinary retry) also keeps every
        // instanceof on the general lineage test.
        if (_instanceofSites.Count == 0 || DisableErrorLane) return [];

        // The operator does not evaluate a class-value expression. Conservatively
        // exclude a declaration with any other value use (including write targets,
        // tuple/destructuring targets, updates, aliases and dynamic access).
        static IEnumerable<SyntaxNode> Descendants(SyntaxNode node)
        {
            yield return node;
            foreach (var child in node.GetChildren())
                foreach (var descendant in Descendants(child))
                    yield return descendant;
        }
        static bool InertVariable(VariableDeclarationSyntax v) =>
            v.Initializer is null or LiteralExpressionSyntax;
        static bool InertClass(ClassDeclarationSyntax c) =>
            c.Decorators.Count == 0 && c.Members.All(m => m switch
            {
                StaticBlockSyntax => false,
                FieldDeclarationSyntax f => f.Decorators.Count == 0 && (!f.IsStatic || f.Initializer is null or LiteralExpressionSyntax),
                ConstructorDeclarationSyntax ctor => ctor.Decorators.Count == 0,
                MethodDeclarationSyntax method => method.Decorators.Count == 0,
                AccessorDeclarationSyntax a => a.Decorators.Count == 0,
                _ => true
            });
        bool inert = source.Members.All(member => member switch
        {
            ImportDeclarationSyntax or ExportDeclarationSyntax or FunctionDeclarationSyntax or
                TypeAliasDeclarationSyntax or InterfaceDeclarationSyntax => true,
            ClassDeclarationSyntax c => InertClass(c),
            // The incumbent parser represents a trailing import semicolon as
            // an empty statement. It is inert, not a top-level expression.
            ExpressionStatementSyntax { Expression: LiteralExpressionSyntax { Token.Kind: TokenKind.Semicolon } } => true,
            VariableDeclarationSyntax v => InertVariable(v),
            VariableDeclarationListSyntax vs => vs.Declarations.All(InertVariable),
            _ => false
        });
        var expressions = Descendants(source).ToArray();
        var staticNames = _instanceofSites.Select(x => x.Syntax.Right).ToHashSet(ReferenceEqualityComparer.Instance);
        var tagged = _taggedReferences.Select(x => x.Allocation).OfType<BoundNewExpression>()
            .ToHashSet(ReferenceEqualityComparer.Instance);
        var eligible = new Dictionary<ClassSymbol, bool>(ReferenceEqualityComparer.Instance);
        bool Eligible(ClassSymbol symbol)
        {
            if (eligible.TryGetValue(symbol, out bool result)) return result;
            var declaration = _instanceofClasses[symbol];
            string name = symbol.Name;
            bool disallowedMember = declaration.Members.Any(m => m switch
            {
                StaticBlockSyntax => true,
                FieldDeclarationSyntax f => f.IsStatic || Special(f.Name),
                MethodDeclarationSyntax method => method.IsStatic || Special(method.Name),
                AccessorDeclarationSyntax a => a.IsStatic || Special(a.Name),
                ConstructorDeclarationSyntax c => c.Parameters.Any(p => p.IsPropertyParameter),
                _ => false
            });
            static bool Special(string member) => member is "prototype" or "__proto__" or "hasInstance" or "Symbol.hasInstance";
            result = inert && _mathClasses[symbol].IsOrdinary &&
                declaration.ImplementedInterfaces.Count == 0 && !symbol.IsExported && namedExports?.Contains(name) != true &&
                !disallowedMember && !name.StartsWith("$class_expr_", StringComparison.Ordinal) &&
                name is not ("Unknown" or "$Box" or "Object" or "Error" or "RangeError" or "TypeError" or "URIError" or
                    "Array" or "ReadonlyArray" or "ArrayBuffer" or "Uint8Array" or "Uint8ClampedArray" or
                    "Map" or "Set" or "Date" or "RegExp" or "Promise" or "Function" or "Generator" or
                    "Boolean" or "BigInt" or "Symbol" or "Math" or "Number" or "String" or "JSON" or
                    "console" or "Console" or "List" or "TextEncoder" or "Record") &&
                System.Text.Encoding.UTF8.GetByteCount(name) <= 1024 &&
                ReferenceEquals(_symbolTable.Lookup(name), symbol) &&
                _mathClasses.Values.Count(c => c.SourceName == name) == 1 &&
                _mathClasses.Values.All(c => !ReferenceEquals(c.Symbol.ClassType.BaseType, symbol.ClassType)) &&
                !expressions.Any(n => n switch
                {
                    IdentifierExpressionSyntax id => id.Name == name && !staticNames.Contains(id),
                    ParameterSyntax p => p.Name == name,
                    BindingElementSyntax b => b.Name == name,
                    ImportDeclarationSyntax i => i.DefaultImport == name ||
                        i.NamedImports.Any(specifier => (specifier.Alias ?? specifier.Name) == name),
                    VariableDeclarationSyntax v => v.Name == name,
                    FunctionDeclarationSyntax f => f.Name == name,
                    TypeAliasDeclarationSyntax t => t.Name == name,
                    InterfaceDeclarationSyntax i => i.Name == name,
                    EnumDeclarationSyntax e => e.Name == name,
                    _ => false
                });
            return eligible[symbol] = result;
        }

        var used = new HashSet<ClassSymbol>(ReferenceEqualityComparer.Instance);
        foreach (var (syntax, operation, lhs, allocation, rhs, origin) in _instanceofSites)
        {
            // A site the declared-class lane cannot prove keeps the general lineage test.
            if (origin != null && !origin.Owner.HasUniqueStorage(origin.Carrier))
                continue;
            if (!Eligible(lhs) || !Eligible(rhs) || mathHooks.Contains(lhs) ||
                _writtenInstanceofOrigins.Contains(allocation) ||
                allocation.Uint8LengthDeclaration is { } specialized &&
                    (specialized.Uint8LengthOwnGetter != null || specialized.Uint8ValueSlot.Field ||
                    specialized.Uint8ValueSlot.Method != null || specialized.Uint8TextSlot.Field ||
                    specialized.Uint8TextSlot.Method != null) || tagged.Contains(allocation))
            {
                continue;
            }
            allocation.DeclaredInstanceofAllocation = lhs;
            operation.InstanceofDeclaration = rhs;
            used.Add(lhs);
            used.Add(rhs);
        }
        return used.OrderBy(symbol => _instanceofClasses[symbol].Range.Start.Offset).ToArray();
    }

    public BoundSourceFile Bind(SourceFileSyntax sourceFile)
    {
        try
        {
            return BindSource(sourceFile);
        }
        // RT-93: reported instead of overflowing the stack, which would end the process.
        catch (StructuralDepthException excessive)
        {
            _diagnostics.Error(excessive.Message, sourceFile.Range.Start, DiagnosticCode.TS2321);
            return new BoundSourceFile(sourceFile.FileName, []);
        }
    }

    private BoundSourceFile BindSource(SourceFileSyntax sourceFile)
    {
        _source = sourceFile;
        _repeatedClassNames = null;
        SetNarrowingSource(sourceFile);
        using var promiseMask = new PromiseValueMask(this, sourceFile.Members.Any(OwnsPromiseValue));
        _mathClasses.Clear();
        _instanceofOwner = null;
        _instanceofClasses.Clear();
        _instanceofConstOrigins.Clear();
        _writtenInstanceofOrigins.Clear();
        _instanceofSites.Clear();
        _moduleRecordClass = null;
        _blockRecordClasses.Clear();
        _taggedReferences.Clear();
        _taggedLocals.Clear();
        _nativeEncoderLocals.Clear();
        _pendingLexicalTextEncoder = sourceFile.Members.Any(DeclaresTextEncoderValue);
        _objectNamespaceAliases.Clear();
        _uint8ConstructorAliases.Clear();
        var namedValueExports = FindNamedValueExportNames(sourceFile);
        _objectAliasesWithNamedExports = FindNamedValueExportDeclarations(sourceFile, namedValueExports);
        _numericEnumMembers.Clear();
        var enumNameCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var declaration in sourceFile.Members.OfType<EnumDeclarationSyntax>())
            enumNameCounts[declaration.Name] = enumNameCounts.GetValueOrDefault(declaration.Name) + 1;
        _currentSourceFileName = sourceFile.FileName;
        _needsClassLineage = false;
        _classDeclarations.Clear();
        _instanceofOperations.Clear();
        var members = new List<BoundNode>();

        // Imports must be visible before type/member/function signature passes:
        // idiomatic TS declarations commonly reference imported interfaces in
        // exported function signatures and callback parameter types.
        foreach (var import in sourceFile.Members.OfType<ImportDeclarationSyntax>())
        {
            var boundImport = BindImport(import);
            if (boundImport != null)
                members.Add(boundImport);
        }

        // Pass 1: type declarations are hoisted so annotations anywhere in the
        // file (including function signatures) resolve against real types.
        // Shells first so members/bases can reference types in any order.
        foreach (var member in sourceFile.Members)
            PreDeclareTypeShell(member);
        SeedErrorOwners(sourceFile);
        foreach (var member in sourceFile.Members)
            PreDeclareTypeMembers(member);
        PreDeclareImplicitConstructors(sourceFile.Members);
        foreach (var alias in sourceFile.Members.OfType<TypeAliasDeclarationSyntax>())
            RegisterTypeAliasExport(alias);

        // Pass 2: function signatures are hoisted so forward references and
        // mutual recursion resolve against complete signatures before bodies bind.
        CheckOverloadImplementations(sourceFile.Members.OfType<FunctionDeclarationSyntax>());
        foreach (var function in sourceFile.Members.OfType<FunctionDeclarationSyntax>())
            DeclareFunctionSignature(function);
        RegisterLambdaPositions(sourceFile.Members);
        foreach (var varDecl in sourceFile.Members.OfType<VariableDeclarationSyntax>())
        {
            if (varDecl.IsConst && varDecl.Initializer is LambdaExpressionSyntax lambda)
                DeclareLambdaSignature(varDecl.Name, lambda, varDecl.IsExported);
            else
                PredeclareLambdaVariable(varDecl);
        }
        foreach (var list in sourceFile.Members.OfType<VariableDeclarationListSyntax>())
            foreach (var varDecl in list.Declarations)
                PredeclareLambdaVariable(varDecl);

        var directErrorExportFunctions = _hasPreparedErrorOwner
            ? new Dictionary<FunctionDeclarationSyntax, FunctionSymbol>(ReferenceEqualityComparer.Instance)
            : null;
        foreach (var member in sourceFile.Members)
        {
            if (member is ImportDeclarationSyntax or ExportDeclarationSyntax)
                continue;

            _instanceofOwner = member is FunctionDeclarationSyntax function ? new InstanceofOwner(function) : null;
            var bound = member is EnumDeclarationSyntax en
                ? BindEnum(en, enumNameCounts[en.Name] == 1 && namedValueExports?.Contains(en.Name) != true)
                : BindTopLevelMember(member);
            _instanceofOwner = null;
            if (member is ClassDeclarationSyntax syntax && bound is BoundClassDeclaration declaration)
                _instanceofClasses.Add(declaration.Symbol, syntax);
            if (directErrorExportFunctions != null && member is FunctionDeclarationSyntax functionSyntax &&
                bound is BoundFunctionDeclaration boundFunction)
                directErrorExportFunctions.Add(functionSyntax, boundFunction.Symbol);
            if (bound != null)
                members.Add(bound);
        }

        RegisterTopLevelSymbols(sourceFile);
        var ordinaryErrorConstructions = FinishErrorOwners(sourceFile, directErrorExportFunctions);
        ReportNeverInitializedLocalReads();
        FinalizeUint8LengthDeclarations();
        FinalizeTaggedReferences(members);
        var mathHooks = FinalizeMathHookClasses();
        var instanceofDeclarations = FinalizeDeclaredInstanceof(sourceFile, namedValueExports, mathHooks);
        return new BoundSourceFile(sourceFile.FileName, members)
        {
            MathHookClasses = mathHooks,
            OrdinaryErrorConstructions = ordinaryErrorConstructions,
            UsesClassLineage = _needsClassLineage || _instanceofOperations.Any(op => op.InstanceofDeclaration == null),
            InstanceofDeclarations = instanceofDeclarations,
            ClassDeclarations = _classDeclarations.Values.ToArray(),
            SuperCalls = _superCalls.ToArray()
        };
    }

    private IReadOnlySet<ClassSymbol> FinalizeMathHookClasses()
    {
        var typeCounts = new Dictionary<TsClassType, int>(ReferenceEqualityComparer.Instance);
        var ownerCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var callableCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        static void Add<K>(Dictionary<K, int> counts, K key) where K : notnull =>
            counts[key] = counts.GetValueOrDefault(key) + 1;
        foreach (var entry in _mathClasses.Values)
        {
            var owner = entry.Symbol.Name; // same declaration owner used by GenerateClass
            Add(typeCounts, entry.Symbol.ClassType);
            Add(ownerCounts, owner);
            if (entry.Declaration is not { } declaration) continue;
            // Count every emitted callable before class-name/lifted-function dedupe.
            foreach (var member in declaration.Members)
            {
                var name = member switch
                {
                    BoundMethodDeclaration method => $"{owner}::{method.Symbol.RuntimeName ?? method.Symbol.Name}",
                    BoundConstructorDeclaration => $"{owner}::.ctor",
                    BoundAccessorDeclaration a => a.IsGetter
                        ? a.Symbol.GetterName ?? $"{owner}::get:{a.Symbol.Name}"
                        : a.Symbol.SetterName ?? $"{owner}::set:{a.Symbol.Name}",
                    BoundStaticBlock block => $"{owner}::static:{block.Ordinal}",
                    _ => null
                };
                if (name != null) Add(callableCounts, name);
            }
        }

        var eligible = new HashSet<ClassSymbol>(ReferenceEqualityComparer.Instance);
        foreach (var entry in _mathClasses.Values)
        {
            if (!entry.IsOrdinary || entry.Declaration is not { } decl ||
                entry.Symbol.ClassType.BaseType != null ||
                typeCounts[entry.Symbol.ClassType] != 1 || ownerCounts[entry.SourceName] != 1 ||
                callableCounts.GetValueOrDefault($"{entry.SourceName}::.ctor") > 1)
                continue;
            var hooks = decl.Members.OfType<BoundMethodDeclaration>().Where(m => m.IsDeclaredMathHook).ToArray();
            if (hooks.Length != 0 && hooks.All(m =>
                callableCounts.GetValueOrDefault($"{entry.SourceName}::{m.Symbol.Name}") == 1))
                eligible.Add(entry.Symbol);
        }
        return eligible;
    }

    // Hosting can export a top-level local through a separate export list.
    // Keep the syntax identity so a same-named const in a nested scope is
    // not confused with that module declaration. External/type-only lists
    // do not export a local value.
    private static HashSet<string>? FindNamedValueExportNames(SourceFileSyntax file)
    {
        HashSet<string>? names = null;
        foreach (var member in file.Members)
        {
            if (member is not ExportDeclarationSyntax
                { ExportKind: ExportDeclarationKind.Named, ModulePath: null, IsTypeOnly: false } list)
                continue;
            foreach (var specifier in list.Specifiers)
                (names ??= new(StringComparer.Ordinal)).Add(specifier.Name);
        }
        return names;
    }

    private static HashSet<VariableDeclarationSyntax>? FindNamedValueExportDeclarations(
        SourceFileSyntax file, HashSet<string>? names)
    {
        if (names == null) return null;
        var result = new HashSet<VariableDeclarationSyntax>(ReferenceEqualityComparer.Instance);
        foreach (var member in file.Members)
        {
            if (member is VariableDeclarationSyntax variable && names.Contains(variable.Name))
                result.Add(variable);
            else if (member is VariableDeclarationListSyntax declarations)
            {
                foreach (var entry in declarations.Declarations)
                    if (names.Contains(entry.Name)) result.Add(entry);
            }
        }
        return result;
    }

    private void RegisterTopLevelSymbols(SourceFileSyntax sourceFile)
    {
        foreach (var member in sourceFile.Members)
        {
            switch (member)
            {
                case FunctionDeclarationSyntax function:
                    RegisterTopLevelSymbol(function.Name);
                    break;
                case ClassDeclarationSyntax cls:
                    RegisterTopLevelSymbol(cls.Name);
                    break;
                case InterfaceDeclarationSyntax iface:
                    RegisterTopLevelSymbol(iface.Name);
                    break;
                case EnumDeclarationSyntax en:
                    RegisterTopLevelSymbol(en.Name);
                    break;
                case TypeAliasDeclarationSyntax alias:
                    _moduleSymbols[alias.Name] = CreateTypeAliasSymbol(alias);
                    break;
                case VariableDeclarationSyntax variable:
                    RegisterTopLevelSymbol(variable.Name);
                    break;
                case VariableDeclarationListSyntax list:
                    foreach (var declaration in list.Declarations)
                        RegisterTopLevelSymbol(declaration.Name);
                    break;
            }
        }
    }

    private void RegisterTopLevelSymbol(string name)
    {
        if (_symbolTable.Lookup(name) is { } symbol)
            _moduleSymbols[name] = symbol;
    }

    private void PreDeclareTypeShell(SyntaxNode member)
    {
        switch (member)
        {
            case ClassDeclarationSyntax cls:
                if (!_classTypes.TryGetValue(cls.Name, out var clsShell))
                {
                    clsShell = new TsClassType(cls.Name);
                    clsShell.TypeParameters.AddRange(cls.GenericParameters.Select(CreateTypeParameterType));
                    _classTypes[cls.Name] = clsShell;
                }
                RememberRecordClassDeclaration(cls.Name, clsShell);
                break;
            case InterfaceDeclarationSyntax iface when !_interfaceTypes.ContainsKey(iface.Name):
                var ifaceShell = new TsInterfaceType(iface.Name);
                ifaceShell.TypeParameters.AddRange(iface.GenericParameters.Select(CreateTypeParameterType));
                _interfaceTypes[iface.Name] = ifaceShell;
                break;
            case EnumDeclarationSyntax en when !_enumTypes.ContainsKey(en.Name):
                _enumTypes[en.Name] = new TsEnumType(en.Name);
                break;

            // Object-shaped aliases (`type Node<T> = { … }`) get an interface
            // shell so self-referential members resolve.
            case TypeAliasDeclarationSyntax { Type: ObjectTypeSyntax } alias
                when !_interfaceTypes.ContainsKey(alias.Name):
                var aliasShell = new TsInterfaceType(alias.Name);
                aliasShell.TypeParameters.AddRange(alias.GenericParameters.Select(CreateTypeParameterType));
                _interfaceTypes[alias.Name] = aliasShell;
                break;
        }
    }

    // Returns true if the base was assigned; false if not assigned
    // (base is not a class, or assigning it would create a cycle).
    // On a cycle, emits exactly one diagnostic and does NOT assign:
    // BaseType stays null and the chain terminates.
    private bool TrySetBaseType(TsClassType classType, TypeSyntax baseTypeSyntax, bool preserveExisting = false)
    {
        bool builtinErrorFallback = false;
        var resolved = baseTypeSyntax is NamedTypeSyntax named
            ? ResolveNamedType(named, out _, out _, out builtinErrorFallback)
            : ResolveType(baseTypeSyntax);
        if (_errorHeritageRelevant || builtinErrorFallback)
            resolved = PrepareErrorHeritage(classType, baseTypeSyntax, resolved, builtinErrorFallback);
        if (preserveExisting || resolved is not TsClassType baseClass)
            return false; // Not a class (interface, primitive, generic TsGenericType, ...):
                          // current behavior preserved: not assigned, no diagnostic.

        // Walk with a REFERENCE-identity visited set (TsType.Equals is by name).
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = baseClass; current != null; current = current.BaseType)
        {
            if (ReferenceEquals(current, classType))
            {
                // Cycle: the base's chain reaches back to the class itself.
                // Covers the direct case (A extends A) and mutual/longer ones (A->B->A, A->B->C->A).
                if (_classesWithCyclicBase.Add(classType))
                    _diagnostics.Error(
                        $"Class '{classType.Name}' cannot extend '{baseClass.Name}': circular inheritance",
                        baseTypeSyntax.Range.Start,
                        DiagnosticCode.TS2019);
                return false; // Do NOT assign: BaseType stays null and the chain terminates.
            }
            if (!seen.Add(current))
            {
                // Pre-existing cycle in the base's chain that does NOT include classType.
                // Unreachable if this helper is the only assignment point:
                // close as false (do not extend a cyclic chain) without a diagnostic,
                // because the cycle is not this class's fault. The walk never hangs:
                // `seen` itself is the walk's guard.
                return false;
            }
        }

        classType.BaseType = baseClass;
        return true;
    }

    // AG: pre-declaración de miembros de una clase, extraída verbatim del
    // caso `ClassDeclarationSyntax` de `PreDeclareTypeMembers`. Se llama
    // desde `PreDeclareTypeMembers` (nivel superior, como hoy) y desde
    // `BindClassCore` (clases locales, antes del pre-pase Z). Idempotente:
    // los diccionarios se sobrescriben con los mismos valores; las firmas de
    // índice se limpian antes de re-añadirlas para no duplicarlas en la
    // segunda llamada.
    private readonly Dictionary<TsClassType, Dictionary<string, TypedDotDeclaration>> _typedDotDeclarations =
        new(ReferenceEqualityComparer.Instance);

    private TypedDotDeclaration? FindTypedDot(TsClassType owner, string key) =>
        _typedDotDeclarations.GetValueOrDefault(owner)?.GetValueOrDefault(key);

    private TypedDotDeclaration? FindTypedDot(TsClassType owner, string key, SyntaxNode source)
    {
        var result = FindTypedDot(owner, key);
        return ReferenceEquals(result?.Source, source) ? result : null;
    }

    private void PreDeclareClassMembers(TsClassType classType, string className,
        IReadOnlyList<SyntaxNode> classMembers)
    {
        classType.IndexSignatures.Clear();
        classType.IsSourceClass = true;
        // Keep this nomination independent of ordinary type/accessor state, which
        // is updated in two passes and can merge a setter with its getter.
        if (classType.TypeParameters.Count == 0 && !_typedDotDeclarations.ContainsKey(classType))
        {
            var declarations = new Dictionary<string, TypedDotDeclaration>(StringComparer.Ordinal);
            var selectors = new List<(string Key, SyntaxNode Source)>();
            foreach (var syntax in classMembers)
                switch (syntax)
                {
                    case MethodDeclarationSyntax { IsStatic: false } m: selectors.Add((m.Name, m)); break;
                    case AccessorDeclarationSyntax { IsStatic: false } a: selectors.Add((a.Name, a)); break;
                    case FieldDeclarationSyntax { IsStatic: false } f: selectors.Add((f.Name, f)); break;
                    case ConstructorDeclarationSyntax c:
                        foreach (var p in c.Parameters)
                            if (p.IsPropertyParameter) selectors.Add((p.Name, p));
                        break;
                }
            foreach (var group in selectors.GroupBy(x => x.Key, StringComparer.Ordinal))
            {
                var readers = group.Where(x => x.Source is not AccessorDeclarationSyntax { IsGetter: false }).ToArray();
                if (readers.Length != 1 || group.Count() > 2 || group.Count() == 2 &&
                    readers[0].Source is not AccessorDeclarationSyntax) continue;
                switch (readers[0].Source)
                {
                    case MethodDeclarationSyntax { HasNonPublicAccess: false, IsPrivateName: false,
                        IsAbstract: false, Body: not null, GenericParameters.Count: 0, Decorators.Count: 0 } m:
                        declarations.Add(group.Key, new(classType, m, group.Key, false));
                        break;
                    case AccessorDeclarationSyntax { HasNonPublicAccess: false, IsPrivateName: false,
                        IsAbstract: false, Body: not null, IsGetter: true, Decorators.Count: 0 } a:
                        declarations.Add(group.Key, new(classType, a, group.Key, true));
                        break;
                }
            }
            if (declarations.Count != 0) _typedDotDeclarations.Add(classType, declarations);
        }
        foreach (var classMember in classMembers)
        {
            switch (classMember)
            {
                case ConstructorDeclarationSyntax ctor:
                    classType.Constructor = new TsMethod("constructor", TsType.Void,
                        ctor.Parameters.Select(CreateTypeParameter).ToList());
                    foreach (var p in ctor.Parameters)
                    {
                        if (p.IsPropertyParameter)
                            classType.Fields[p.Name] = new TsField(p.Name, CreateParameterSymbol(p).Type);
                    }
                    break;

                case FieldDeclarationSyntax field:
                    classType.Fields[field.Name] = new TsField(field.Name, ResolveType(field.TypeAnnotation))
                    {
                        IsReadonly = field.IsReadonly,
                        IsStatic = field.IsStatic,
                        IsAbstract = field.IsAbstract,
                        IsPrivateName = field.IsPrivateName,
                        RuntimeName = GetRuntimeFieldName(className, field.Name, field.IsPrivateName)
                    };
                    break;

                case MethodDeclarationSyntax method:
                    PushTypeParameters(method.GenericParameters);
                    var classMethod = new TsMethod(method.Name,
                        ResolveType(method.ReturnType) ?? TsType.Void,
                        method.Parameters.Select(CreateTypeParameter).ToList())
                    {
                        IsStatic = method.IsStatic,
                        IsAbstract = method.IsAbstract,
                        HasManagedBody = method.Body != null,
                        IsOptionalSignature = method.IsOptional,
                        ManagedDeclaration = method,
                        IsPrivateName = method.IsPrivateName,
                        RuntimeName = GetRuntimeMemberName(className, method.Name, method.IsPrivateName)
                    };
                    classMethod.TypeParameters.AddRange(method.GenericParameters.Select(CreateTypeParameterType));
                    classType.Methods[method.Name] = classMethod;
                    PopTypeParameters();
                    break;

                case AccessorDeclarationSyntax accessor:
                {
                    var valueType = accessor.IsGetter
                        ? ResolveType(accessor.TypeAnnotation) ?? TsType.Any
                        : accessor.Parameter != null
                            ? CreateParameterSymbol(accessor.Parameter).Type
                            : TsType.Any;
                    if (!classType.Properties.TryGetValue(accessor.Name, out var property))
                    {
                        property = new TsProperty(accessor.Name, valueType)
                        {
                            IsStatic = accessor.IsStatic,
                            IsAbstract = accessor.IsAbstract,
                            IsPrivateName = accessor.IsPrivateName,
                            RuntimeName = GetRuntimeFieldName(className, accessor.Name, accessor.IsPrivateName),
                            DeclaringClassName = className
                        };
                        classType.Properties[accessor.Name] = property;
                    }
                    if (accessor.IsGetter)
                    {
                        property.HasGetter = true;
                        property.GetterName = AccessorFunctionName(className, accessor, getter: true);
                    }
                    else
                    {
                        property.HasSetter = true;
                        property.SetterName = AccessorFunctionName(className, accessor, getter: false);
                        property.IsReadonly = false;
                    }
                    break;
                }

                case IndexSignatureSyntax indexSignature:
                    classType.IndexSignatures.Add(new TsIndexSignature(
                        ResolveType(indexSignature.KeyType),
                        ResolveType(indexSignature.ValueType))
                    {
                        IsReadonly = indexSignature.IsReadonly
                    });
                    break;

                case PropertyDeclarationSyntax prop:
                    classType.Properties[prop.Name] = new TsProperty(prop.Name, ResolveType(prop.TypeAnnotation));
                    break;
            }
        }
    }

    private void PreDeclareTypeMembers(SyntaxNode member)
    {
        switch (member)
        {
            case TypeAliasDeclarationSyntax alias:
                PushTypeParameters(alias.GenericParameters);
                if (alias.Type is ObjectTypeSyntax objType)
                {
                    var shell = _interfaceTypes[alias.Name];
                    foreach (var m in objType.Members)
                    {
                        var memberType = ResolveType(m.Type);
                        if (m.IsOptional && memberType is not TsNullableType)
                            memberType = new TsNullableType(memberType);
                        shell.Properties[m.Name] = new TsProperty(m.Name, memberType)
                        {
                            IsReadonly = m.IsReadonly
                        };
                    }
                }
                else
                {
                    _typeAliasDeclarations[alias.Name] = alias;
                    if (alias.GenericParameters.Count == 0)
                        _typeAliases[alias.Name] = ResolveType(alias.Type);
                }
                PopTypeParameters();
                break;
            case ClassDeclarationSyntax cls:
                if (!_classTypes.TryGetValue(cls.Name, out var classType))
                    break;
                classType.IsAbstract = cls.IsAbstract;

                PushTypeParameters(cls.GenericParameters);

                if (cls.BaseType != null)
                    TrySetBaseType(classType, cls.BaseType);

                PreDeclareClassMembers(classType, cls.Name, cls.Members);

                PopTypeParameters();
                break;

            case InterfaceDeclarationSyntax iface:
            {
                var ifaceType = _interfaceTypes[iface.Name];
                PushTypeParameters(iface.GenericParameters);
                ResolveExtendedInterfaces(iface, ifaceType);
                foreach (var m in iface.Members)
                {
                    if (m is FieldDeclarationSyntax field)
                        ifaceType.Properties[field.Name] = new TsProperty(field.Name, ResolveType(field.TypeAnnotation))
                        {
                            IsReadonly = field.IsReadonly
                        };
                    else if (m is MethodDeclarationSyntax method)
                    {
                        PushTypeParameters(method.GenericParameters);
                        var interfaceMethod = new TsMethod(method.Name,
                            ResolveType(method.ReturnType) ?? TsType.Void,
                            method.Parameters.Select(CreateTypeParameter).ToList());
                        interfaceMethod.TypeParameters.AddRange(method.GenericParameters.Select(CreateTypeParameterType));
                        if (method.IsOptional)
                            ifaceType.Properties[method.Name] = OptionalMethodProperty(interfaceMethod);
                        else
                            ifaceType.Methods[method.Name] = interfaceMethod;
                        PopTypeParameters();
                    }
                }
                PopTypeParameters();
                break;
            }
        }
    }

    // RT-29: top-level statements that own a lexical scope run inside the module
    // initialiser. Declarations nested in them are locals of that initialiser, so
    // they bind one function level deeper; direct top-level declarations stay
    // module-scoped globals (depth 0).
    private static bool IsNestedScopeStatement(SyntaxNode node) => node is
        IfStatementSyntax or SwitchStatementSyntax or WhileStatementSyntax or DoWhileStatementSyntax or
        ForStatementSyntax or TryStatementSyntax or ForOfStatementSyntax or ForInStatementSyntax or
        LabelledStatementSyntax or BlockStatementSyntax;

    private bool _inNestedTopLevelStatement;

    private BoundNode? BindTopLevelMember(SyntaxNode member)
    {
        if (!IsNestedScopeStatement(member))
            return BindNode(member);
        bool previousNested = _inNestedTopLevelStatement;
        _inNestedTopLevelStatement = true;
        _functionDepth++;
        try
        {
            return BindNode(member);
        }
        finally
        {
            _functionDepth--;
            _inNestedTopLevelStatement = previousNested;
        }
    }

    private BoundNode? BindNode(SyntaxNode node)
    {
        return node switch
        {
            FunctionDeclarationSyntax { IsOverloadSignature: true } => null,
            FunctionDeclarationSyntax func => BindFunction(func),
            ClassDeclarationSyntax cls => BindClass(cls),
            InterfaceDeclarationSyntax iface => BindInterface(iface),
            EnumDeclarationSyntax en => BindEnum(en),
            ImportDeclarationSyntax import => BindImport(import),
            TypeAliasDeclarationSyntax => null,
            ExportDeclarationSyntax => null,
            StatementSyntax stmt => BindStatement(stmt),
            _ => null
        };
    }

    private BoundFunctionDeclaration BindFunction(FunctionDeclarationSyntax func)
    {
        var sym = _symbolTable.Lookup(func.Name) is FunctionSymbol declared && declared.Location.Equals(func.Range)
            ? declared
            : DeclareFunctionSignature(func);
        PushTypeParameters(func.GenericParameters);
        _symbolTable.PushScope();

        _functionDepth++; _hoistedBodyDepths.Add(_functionDepth);
        var collector = new List<Symbol>();
        _captureCollectors.Add((_functionDepth, collector));

        var ownedReceiver = NewReceiver(
            BoundReceiverKind.OrdinaryInvocation, TsType.Any, func.Range, _functionDepth);
        var previousReceiver = EnterReceiver(ownedReceiver);

        using var promiseMask = new PromiseValueMask(this, sym.Parameters.Any(p => p.Name == PromiseValueName));
        foreach (var p in sym.Parameters)
            DefineWithDepth(p);
        BindParameterDefaultValues(func.Parameters, sym.Parameters);

        var prevReturnType = _currentFunctionReturnType;
        var prevIsAsync = _currentFunctionIsAsync;
        var prevIsGenerator = _currentFunctionIsGenerator;
        _currentFunctionIsAsync = sym.IsAsync;
        _currentFunctionIsGenerator = sym.IsGenerator;
        var prevYieldAnnotation = _currentYieldAnnotation;
        _currentYieldAnnotation = sym.IsGenerator ? func.ReturnType : null;
        _currentFunctionReturnType = BodyReturnType(sym.Type, sym.IsAsync);
        var body = BindBodyWithInt64ReturnProvenance(func.Body, func.ReturnType, sym.Type);
        _currentFunctionReturnType = prevReturnType;
        _currentFunctionIsAsync = prevIsAsync;
        _currentFunctionIsGenerator = prevIsGenerator;
        _currentYieldAnnotation = prevYieldAnnotation;

        RestoreReceiver(previousReceiver);
        _captureCollectors.RemoveAt(_captureCollectors.Count - 1);
        _hoistedBodyDepths.RemoveAt(_hoistedBodyDepths.Count - 1); _functionDepth--;
        _symbolTable.PopScope();
        PopTypeParameters();

        // For a statically bound factory with no return annotation, keep the
        // actual class allocation as evidence for a later tagged dot reference.
        // Do not change its ordinary call type or infer through arbitrary flow.
        if (func.ReturnType == null && !sym.IsAsync && !sym.IsGenerator &&
            body is BoundBlockStatement factory && factory.Statements.Count > 0 &&
            factory.Statements[^1] is BoundReturnStatement { Value: BoundNewExpression returned } &&
            factory.Statements.Take(factory.Statements.Count - 1).All(statement => statement is BoundExpressionStatement))
            sym.TaggedReceiverType = returned.Type;

        var declaration = new BoundFunctionDeclaration(sym, body!)
        {
            Receiver = ownedReceiver,
            IsOrdinaryFactoryDeclaration = func.ReturnType == null && !sym.IsAsync && !sym.IsGenerator &&
                func.GenericParameters.Count == 0
        };
        declaration.CapturedVariables.AddRange(collector);
        return declaration;
    }

    private FunctionSymbol DeclareLambdaSignature(
        string name,
        LambdaExpressionSyntax lambda,
        bool exported,
        TsFunctionType? contextualType = null)
    {
        if (_symbolTable.Lookup(name) is FunctionSymbol existing && existing.Location.Equals(lambda.Range))
            return existing;

        PushTypeParameters(lambda.GenericParameters);
        var declaredReturnType = lambda.ReturnType != null
            ? ResolveType(lambda.ReturnType)
            : contextualType?.ReturnType ?? TsType.Any;
        var returnType = lambda.IsGenerator
            ? TsType.Any
            : NormalizeFunctionReturnType(declaredReturnType, lambda.IsAsync);
        var sym = new FunctionSymbol(name, returnType, lambda.Range)
        {
            IsAsync = lambda.IsAsync,
            IsGenerator = lambda.IsGenerator,
            IsExported = exported
        };
        AssignLocalLinkName(sym, name, lambda.Range);
        sym.TypeParameters.AddRange(lambda.GenericParameters.Select(CreateTypeParameterType));
        for (int i = 0; i < lambda.Parameters.Count; i++)
        {
            var parameter = lambda.Parameters[i];
            var parameterType = !parameter.TypeWasInferred
                ? ResolveType(parameter.TypeAnnotation)
                : contextualType != null && i < contextualType.Parameters.Count
                    ? ResolveDefaultParameterType(contextualType.Parameters[i], parameter.DefaultValue)
                    : TsType.Any;
            sym.Parameters.Add(CreateParameterSymbol(parameter, parameterType));
        }
        ApplyTypePredicateSignature(sym, lambda.ReturnType);
        ApplyAssertionSignature(sym, lambda.ReturnType);
        PopTypeParameters();
        _symbolTable.Define(sym);
        if (sym.IsExported)
            _exports[name] = sym;
        return sym;
    }

    private BoundFunctionDeclaration BindLambdaAsFunction(
        string name,
        LambdaExpressionSyntax lambda,
        bool exported,
        TsFunctionType? contextualType = null,
        bool hoistedDeclaration = false)
    {
        // Reuse only the signature hoisted for THIS declaration (matched by
        // source range); otherwise a shadowed outer name would be clobbered.
        var sym = _symbolTable.Lookup(name) is FunctionSymbol hoisted && hoisted.Location.Equals(lambda.Range)
            ? hoisted
            : DeclareLambdaSignature(name, lambda, exported, contextualType);
        PushTypeParameters(lambda.GenericParameters);
        _symbolTable.PushScope();

        _functionDepth++; if (hoistedDeclaration) _hoistedBodyDepths.Add(_functionDepth);
        var collector = new List<Symbol>();
        _captureCollectors.Add((_functionDepth, collector));

        var ownedReceiver = !lambda.IsOrdinaryFunction ? null : NewReceiver(
            BoundReceiverKind.OrdinaryInvocation, TsType.Any, lambda.Range, _functionDepth);
        if (ownedReceiver != null && lambda.IsMethodShorthand)
            _shorthandMethodReceivers.Add(ownedReceiver);
        var previousReceiver = ownedReceiver != null ? EnterReceiver(ownedReceiver) : default;

        using var promiseMask = new PromiseValueMask(this,
            lambda.OrdinarySelfName == PromiseValueName || sym.Parameters.Any(p => p.Name == PromiseValueName));
        foreach (var p in sym.Parameters)
            DefineWithDepth(p);
        BindParameterDefaultValues(lambda.Parameters, sym.Parameters);

        var prevReturnType = _currentFunctionReturnType;
        var prevIsAsync = _currentFunctionIsAsync;
        var prevIsGenerator = _currentFunctionIsGenerator;
        _currentFunctionIsAsync = sym.IsAsync;
        _currentFunctionIsGenerator = sym.IsGenerator;
        var prevYieldAnnotation = _currentYieldAnnotation;
        _currentYieldAnnotation = sym.IsGenerator ? lambda.ReturnType : null;
        _currentFunctionReturnType = sym.Type is TsAnyType ? null : BodyReturnType(sym.Type, sym.IsAsync);
        var body = BindBodyWithInt64ReturnProvenance(lambda.Body, lambda.ReturnType, sym.Type);
        _currentFunctionReturnType = prevReturnType;
        _currentFunctionIsAsync = prevIsAsync;
        _currentFunctionIsGenerator = prevIsGenerator;
        _currentYieldAnnotation = prevYieldAnnotation;

        if (ownedReceiver != null)
            RestoreReceiver(previousReceiver);
        _captureCollectors.RemoveAt(_captureCollectors.Count - 1);
        if (hoistedDeclaration) _hoistedBodyDepths.RemoveAt(_hoistedBodyDepths.Count - 1); _functionDepth--;
        _symbolTable.PopScope();
        PopTypeParameters();

        var declaration = new BoundFunctionDeclaration(sym, body!) { Receiver = ownedReceiver };
        declaration.CapturedVariables.AddRange(collector);
        return declaration;
    }

    // RT-57: signatures are type-level only, so a name that has signatures needs a body in the same scope (tsc TS2391).
    // Adjacency is not required (the engine keeps accepting separated signatures). Reported at the last signature.
    private void CheckOverloadImplementations(IEnumerable<FunctionDeclarationSyntax> functions)
    {
        var declarations = functions.ToList();
        // RT-57: two bodies of one name in a scope (tsc TS2393). Module level used to reach the verifier ('duplicate
        // function name', no location); a local duplicate was silently accepted with the last one winning.
        foreach (var group in declarations.Where(f => !f.IsOverloadSignature).GroupBy(f => f.Name))
            foreach (var duplicate in group.Skip(1))
                _diagnostics.Error($"Duplicate function implementation '{group.Key}'", duplicate.Range.Start, DiagnosticCode.TS2393);
        foreach (var group in declarations.Where(f => f.IsOverloadSignature).GroupBy(f => f.Name))
        {
            if (declarations.Any(f => !f.IsOverloadSignature && f.Name == group.Key))
                continue;
            _diagnostics.Error("Function implementation is missing or not immediately following the declaration",
                group.Last().Range.Start, DiagnosticCode.TS2391);
        }
    }

    private FunctionSymbol DeclareFunctionSignature(FunctionDeclarationSyntax func)
    {
        if (_symbolTable.Lookup(func.Name) is FunctionSymbol existing && existing.Location.Equals(func.Range))
            return existing;

        PushTypeParameters(func.GenericParameters);
        var declaredReturnType = func.ReturnType != null
            ? ResolveType(func.ReturnType)
            : TsType.Any;
        var returnType = func.IsGenerator
            ? TsType.Any
            : NormalizeFunctionReturnType(declaredReturnType, func.IsAsync);

        if (func.IsOverloadSignature)
        {
            var overload = new TsFunctionType(
                func.Parameters.Select(CreateTypeParameter).ToList(),
                returnType);
            if (_symbolTable.Lookup(func.Name) is FunctionSymbol overloadedFunction)
            {
                overloadedFunction.Overloads.Add(overload);
                PopTypeParameters();
                return overloadedFunction;
            }

            var overloadOnly = new FunctionSymbol(func.Name, returnType, func.Range)
            {
                IsAsync = func.IsAsync,
                IsGenerator = func.IsGenerator,
                IsExported = func.Modifiers.Any(m => m.Token.Kind == TokenKind.ExportKeyword)
            };
            AssignLocalLinkName(overloadOnly, func.Name, func.Range);
            overloadOnly.Overloads.Add(overload);
            _symbolTable.Define(overloadOnly);
            PopTypeParameters();
            return overloadOnly;
        }

        var sym = new FunctionSymbol(func.Name, returnType, func.Range)
        {
            IsAsync = func.IsAsync,
            IsGenerator = func.IsGenerator,
            IsExported = func.Modifiers.Any(m => m.Token.Kind == TokenKind.ExportKeyword)
        };
        AssignLocalLinkName(sym, func.Name, func.Range);
        if (_symbolTable.Lookup(func.Name) is FunctionSymbol priorOverloads)
            sym.Overloads.AddRange(priorOverloads.Overloads);
        sym.TypeParameters.AddRange(func.GenericParameters.Select(CreateTypeParameterType));
        foreach (var parameter in func.Parameters)
            sym.Parameters.Add(CreateParameterSymbol(parameter));
        ApplyTypePredicateSignature(sym, func.ReturnType);
        ApplyAssertionSignature(sym, func.ReturnType);
        PopTypeParameters();
        _symbolTable.Define(sym);
        if (sym.IsExported)
            _exports[GetExportName(func, func.Name)] = sym;
        return sym;
    }

    private void ApplyTypePredicateSignature(FunctionSymbol symbol, TypeSyntax? returnType)
    {
        if (returnType is not TypePredicateSyntax predicate)
            return;

        if (symbol.Parameters.All(parameter => parameter.Name != predicate.ParameterName))
        {
            _diagnostics.Error(
                $"Type predicate parameter '{predicate.ParameterName}' must be declared in function parameters",
                predicate.Range.Start);
            return;
        }

        symbol.Type = TsType.Bool;
        symbol.TypePredicateParameterName = predicate.ParameterName;
        symbol.TypePredicateTargetType = ResolveType(predicate.TargetType);
    }

    private void ApplyAssertionSignature(FunctionSymbol symbol, TypeSyntax? returnType)
    {
        if (returnType is not AssertionTypeSyntax assertion)
            return;

        if (symbol.Parameters.All(parameter => parameter.Name != assertion.ParameterName))
        {
            _diagnostics.Error(
                $"Assertion parameter '{assertion.ParameterName}' must be declared in function parameters",
                assertion.Range.Start);
            return;
        }

        symbol.Type = TsType.Void;
        symbol.AssertionParameterName = assertion.ParameterName;
        symbol.AssertionTargetType = assertion.TargetType != null
            ? ResolveType(assertion.TargetType)
            : null;
    }

    private ParameterSymbol CreateParameterSymbol(ParameterSyntax parameter, TsType? contextualType = null)
    {
        var parameterType = !parameter.TypeWasInferred
            ? ResolveType(parameter.TypeAnnotation)
            : contextualType ?? InferParameterTypeFromDefault(parameter.DefaultValue) ?? TsType.Any;

        return new ParameterSymbol(parameter.Name, parameterType, parameter.Range)
        {
            HasDefault = parameter.DefaultValue != null,
            IsTypeInferred = parameter.TypeWasInferred,
            IsRest = parameter.IsRest
        };
    }

    private TsParameter CreateTypeParameter(ParameterSyntax parameter)
    {
        var symbol = CreateParameterSymbol(parameter);
        return new TsParameter(symbol.Name, symbol.Type)
        {
            HasDefault = symbol.HasDefault,
            DefaultValue = symbol.DefaultValue,
            IsRest = symbol.IsRest
        };
    }

    private static TsParameter CreateTypeParameter(ParameterSymbol symbol) =>
        new(symbol.Name, symbol.Type)
        {
            HasDefault = symbol.HasDefault,
            DefaultValue = symbol.DefaultValue,
            IsRest = symbol.IsRest
        };

    private static CallParameter ToCallParameter(ParameterSymbol symbol) =>
        new(symbol.Name, symbol.Type, symbol.HasDefault || symbol.Type is TsNullableType, symbol.IsRest);

    // Ciclo 10 (W, W-2): el tipo función de una referencia a función/método,
    // construido desde sus parámetros declarados y su tipo de retorno.
    private static TsFunctionType FunctionTypeOf(
        IReadOnlyList<ParameterSymbol> parameters, TsType returnType,
        bool hasDynamicSignature = false)
    {
        var fnType = new TsFunctionType(
            parameters.Select(p => new TsParameter(p.Name, p.Type)
            {
                HasDefault = p.HasDefault,
                DefaultValue = p.DefaultValue,
                IsRest = p.IsRest
            }).ToList(),
            returnType);
        fnType.HasDynamicSignature = hasDynamicSignature;
        return fnType;
    }

    private static CallParameter ToCallParameter(TsParameter parameter) =>
        new(parameter.Name, parameter.Type, parameter.HasDefault || parameter.Type is TsNullableType, parameter.IsRest);

    private static string GetRuntimeFieldName(string className, string memberName, bool isPrivateName) =>
        isPrivateName
            ? $"\uE000private:{className}:{memberName.TrimStart('#')}"
            : memberName;

    private static string GetRuntimeMemberName(string className, string memberName, bool isPrivateName) =>
        isPrivateName
            ? $"#{className}:{memberName.TrimStart('#')}"
            : memberName;

    private TsType? InferParameterTypeFromDefault(ExpressionSyntax? expression)
    {
        if (expression == null)
            return null;

        return expression switch
        {
            LiteralExpressionSyntax literal => InferLiteralType(literal),
            ArrayLiteralExpressionSyntax array => InferArrayLiteralType(array),
            ObjectLiteralExpressionSyntax => TsType.Any,
            _ => null
        };
    }

    private static TsType? InferLiteralType(LiteralExpressionSyntax literal) =>
        literal.Token.Kind switch
        {
            TokenKind.IntegerLiteral when literal.Token.Value is System.Numerics.BigInteger => TsType.BigInt,
            TokenKind.IntegerLiteral when literal.Token.Value is long value && value is >= int.MinValue and <= int.MaxValue => TsType.Int32,
            TokenKind.IntegerLiteral when literal.Token.Value is long => TsType.Int64,
            TokenKind.IntegerLiteral => TsType.Int32,
            TokenKind.FloatLiteral => literal.Token.Value is decimal ? TsType.Decimal : TsType.Float64,
            TokenKind.StringLiteral => TsType.String,
            TokenKind.TrueLiteral or TokenKind.FalseLiteral => TsType.Bool,
            TokenKind.NullLiteral => TsType.Null,
            _ => null
        };

    private TsType InferArrayLiteralType(ArrayLiteralExpressionSyntax array)
    {
        if (array.Elements.Count == 0)
            return new TsArrayType(TsType.Any);

        var elementTypes = array.Elements
            .Select(InferParameterTypeFromDefault)
            .Where(type => type != null)
            .Cast<TsType>()
            .Select(WidenLiteralType)
            .ToList();

        if (elementTypes.Count != array.Elements.Count)
            return new TsArrayType(TsType.Any);

        var first = elementTypes[0];
        return elementTypes.All(type => TsType.IsCompatibleWith(type, first) && TsType.IsCompatibleWith(first, type))
            ? new TsArrayType(first)
            : new TsArrayType(TsType.Any);
    }

    private TsType ResolveDefaultParameterType(TsParameter contextualParameter, ExpressionSyntax? defaultValue)
    {
        if (defaultValue != null && contextualParameter.Type is TsNullableType nullable)
            return nullable.ElementType;

        return contextualParameter.Type;
    }

    private void BindParameterDefaultValues(IReadOnlyList<ParameterSyntax> syntaxParameters, IReadOnlyList<ParameterSymbol> symbols)
    {
        for (int i = 0; i < syntaxParameters.Count && i < symbols.Count; i++)
        {
            var syntaxParameter = syntaxParameters[i];
            var symbol = symbols[i];
            if (syntaxParameter.DefaultValue == null)
                continue;

            var defaultExpression = symbol.IsTypeInferred
                ? BindExpression(syntaxParameter.DefaultValue)
                : BindExpressionWithExpectedType(syntaxParameter.DefaultValue, symbol.Type);
            symbol.HasDefault = true;
            symbol.DefaultExpression = defaultExpression;

            if (symbol.IsTypeInferred && symbol.Type is TsAnyType && defaultExpression.Type is not TsAnyType and not TsNullType and not TsPrimitiveType { Name: "void" })
                symbol.Type = defaultExpression.Type;
            else if (!symbol.IsTypeInferred && !TsType.IsCompatibleWith(defaultExpression.Type, symbol.Type))
                _diagnostics.Error(
                    $"Default value for parameter '{symbol.Name}' has type '{defaultExpression.Type}', which is not assignable to '{symbol.Type}'",
                    syntaxParameter.DefaultValue.Range.Start);
            else if (!symbol.IsTypeInferred && !symbol.IsRest &&
                     TryStripUndefined(symbol.Type, out var declared) && declared != null && symbol.Type is TsUnionType &&
                     TryStripUndefined(defaultExpression.Type, out _) == false)
                // RT-40: the default was checked against the declared `T | undefined`; the body only
                // sees `T` because an absent or undefined argument is replaced by the default.
                symbol.Type = declared;
        }
    }

    private void RememberRecordClassDeclaration(string name, TsClassType type)
    {
        if (name != "Record") return;
        if (_blockRecordClasses.Count == 0)
            _moduleRecordClass = type;
        else
            _blockRecordClasses[^1] = type;
    }

    private TsClassType? FindRecordClassDeclaration() =>
        _blockRecordClasses.LastOrDefault(type => type != null) ?? _moduleRecordClass;

    private BoundClassDeclaration BindClass(ClassDeclarationSyntax cls)
    {
        if (cls.Name == "Record")
            PreDeclareTypeShell(cls);
        return BindClassCore(cls.Name, cls.GenericParameters, cls.BaseType, cls.Members, cls.Range, defineSymbol: true,
            isExported: IsExported(cls), isAbstract: cls.IsAbstract,
            exportName: GetExportName(cls, cls.Name),
            decorators: cls.Decorators);
    }

    private BoundClassExpression BindClassExpression(ClassExpressionSyntax cls)
    {
        using var promiseMask = new PromiseValueMask(this, cls.Name == PromiseValueName);
        var name = cls.Name ?? AnonymousClassName(cls, $"$class_expr_{_lambdaCounter++}");
        var declaration = BindClassCore(name, cls.GenericParameters, cls.BaseType, cls.Members, cls.Range,
            defineSymbol: false, isExported: false, isAbstract: false, decorators: Array.Empty<DecoratorSyntax>());
        return new BoundClassExpression(declaration);
    }

    private BoundClassDeclaration BindClassCore(
        string name,
        IReadOnlyList<GenericParameterSyntax> genericParameters,
        TypeSyntax? baseTypeSyntax,
        IReadOnlyList<SyntaxNode> classMembers,
        SourceRange range,
        bool defineSymbol,
        bool isExported,
        bool isAbstract = false,
        string? exportName = null,
        IReadOnlyList<DecoratorSyntax>? decorators = null)
    {
        if (!_classTypes.TryGetValue(name, out var classType))
        {
            classType = new TsClassType(name);
            _classTypes[name] = classType;
        }

        if (baseTypeSyntax != null && (classType.BaseType == null || _hasPreparedErrorOwner))
            TrySetBaseType(classType, baseTypeSyntax, preserveExisting: classType.BaseType != null);

        classType.IsSourceClass = true;
        var sym = new ClassSymbol(name, classType, range)
        {
            IsExported = isExported,
            IsAbstract = isAbstract
        };
        classType.IsAbstract = isAbstract;

        if (defineSymbol)
            _symbolTable.Define(sym);
        bool decorated = (decorators?.Count ?? 0) != 0 || classMembers.Any(member => member switch
        {
            MethodDeclarationSyntax method => method.Decorators.Count != 0,
            FieldDeclarationSyntax field => field.Decorators.Count != 0,
            AccessorDeclarationSyntax accessor => accessor.Decorators.Count != 0,
            ConstructorDeclarationSyntax ctor => ctor.Decorators.Count != 0,
            _ => false
        });
        var mathCandidate = new MathClassCandidate(sym, name, defineSymbol && !isAbstract && !decorated
            && baseTypeSyntax == null && genericParameters.Count == 0);
        _mathClasses.Add(sym, mathCandidate);
        PushTypeParameters(genericParameters);
        _symbolTable.PushScope();

        var members = new List<BoundNode>();
        var prevClass = _currentClassType;
        _currentClassType = classType;
        var previousReceiver = EnterReceiver(AbsentReceiver);
        var constructorReceiver = NewReceiver(BoundReceiverKind.ClassPhantom, classType, range, _functionDepth + 1);
        // A declaration without `extends` has no `super`, whatever a homonym of it extends.
        var superHome = baseTypeSyntax != null ? classType : null;
        var previousSuperHome = _declaredSuperHome;
        _declaredSuperHome = superHome;
        AllowSuper(constructorReceiver);
        // AG: pre-declaración de miembros antes del pre-pase Z, para que
        // `this.<campo>` en un inicializador resuelva contra `Fields` ya
        // poblados (las clases locales no pasan por `PreDeclareTypeMembers`).
        PreDeclareClassMembers(classType, name, classMembers);
        // Z: pre-pase de inicializadores de campo. Se ligan aquí (en orden de
        // declaración) para que el caso ctor — que puede aparecer antes que los
        // campos — disponga de todos ellos al insertarlos en el cuerpo, y para
        // que `this.<campo>` resuelva contra el pre-pase de miembros
        // (PreDeclareTypeMembers) con independencia del orden.
        // (El campo `private bool _inStaticInitializer;` se declara en Z-B3.)
        var boundInitializers = new Dictionary<string, BoundNode>(StringComparer.Ordinal);
        var instanceInitializerStatements = new List<BoundNode>();
        foreach (var classMember in classMembers)
        {
            if (classMember is not FieldDeclarationSyntax field || field.Initializer == null)
                continue;
            var fieldType = ResolveType(field.TypeAnnotation);
            BoundNode boundInitializer;
            var initializerReceiver = EnterReceiver(field.IsStatic ? ForbiddenStaticReceiver : constructorReceiver);
            if (field.IsStatic)
                _inStaticInitializer = true;
            else
                _functionDepth++; // The prebound expressions execute in this class's ctor.
            boundInitializer = BindExpressionWithExpectedType(field.Initializer, fieldType);
            if (!field.IsStatic)
                _functionDepth--;
            RestoreReceiver(initializerReceiver);
            // Z-D9: mismo chequeo que la declaración de variable (Binder.cs:1796).
            if (!TsType.IsCompatibleWith(boundInitializer.Type, fieldType) && !IsToInt32Normalized(boundInitializer, fieldType))
                _diagnostics.Error(
                    $"Type mismatch: cannot assign {boundInitializer.Type} to {fieldType}{IntegerHint(boundInitializer, fieldType)}",
                    field.Range.Start);
            boundInitializer = CoerceForBigInt(boundInitializer, fieldType);
            boundInitializers[field.Name] = boundInitializer;
            if (!field.IsStatic)
            {
                // La asignación sintetizada usa un FieldSymbol construido desde
                // la entrada pre-registrada, exactamente como hace BindMemberAccess
                // al resolver `this.<campo>` (Binder.cs:3747-3760).
                var targetField = new FieldSymbol(field.Name, fieldType, field.Range)
                {
                    IsReadonly = field.IsReadonly,
                    IsStatic = false,
                    IsAbstract = field.IsAbstract,
                    IsPrivateName = field.IsPrivateName,
                    RuntimeName = GetRuntimeFieldName(name, field.Name, field.IsPrivateName)
                };
                instanceInitializerStatements.Add(new BoundExpressionStatement(
                    new BoundAssignmentExpression(
                        new BoundMemberAccessExpression(new BoundThisExpression(classType) { Receiver = constructorReceiver }, targetField),
                        boundInitializer)));
            }
        }
        int staticOrdinal = 0;
        foreach (var member in classMembers)
        {
            var bound = BindClassMember(member, classType, boundInitializers, instanceInitializerStatements, constructorReceiver, staticOrdinal);
            if (bound != null)
            {
                members.Add(bound);
                if (bound is BoundStaticBlock)
                    staticOrdinal++;
            }
        }
        _currentClassType = prevClass;
        _declaredSuperHome = previousSuperHome;
        RestoreReceiver(previousReceiver);

        _symbolTable.PopScope();
        PopTypeParameters();

        // RT-12b / RT-62: a derived class without its own constructor gets the implicit
        // `constructor(...base params) { super(...); <initializers> }` of TypeScript, so
        // `class NotFound extends Failure {}` forwards (code, message) up to Error and
        // `class B extends A {}` forwards its arguments to the constructor of any script ancestor.
        if (!members.Any(m => m is BoundConstructorDeclaration) && classType.BaseType is { } forwardBase &&
            NeedsForwardingConstructor(forwardBase))
        {
            var inheritedParameters = InheritedConstructor(forwardBase)?.Parameters ?? new List<TsParameter>();
            var implicitCtor = new MethodSymbol("constructor", TsType.Void, range)
            {
                IsStatic = false,
                AccessModifier = TsAccessModifier.Public
            };
            var implicitParameters = new List<TsParameter>();
            var forwarded = new List<BoundNode>();
            foreach (var (baseParameter, index) in inheritedParameters.Select((p, i) => (p, i)))
            {
                var forwardedSymbol = new ParameterSymbol(
                    string.IsNullOrEmpty(baseParameter.Name) ? $"$arg{index}" : baseParameter.Name, baseParameter.Type, range)
                {
                    HasDefault = baseParameter.HasDefault,
                    IsRest = baseParameter.IsRest
                };
                implicitCtor.Parameters.Add(forwardedSymbol);
                implicitParameters.Add(new TsParameter(forwardedSymbol.Name, forwardedSymbol.Type)
                    { HasDefault = baseParameter.HasDefault, IsRest = baseParameter.IsRest });
                var value = new BoundVariableExpression(forwardedSymbol);
                forwarded.Add(forwardedSymbol.IsRest ? new BoundSpreadExpression(value) : value);
            }
            classType.Constructor = new TsMethod("constructor", TsType.Void, implicitParameters);
            var implicitBody = new List<BoundNode>
            {
                new BoundExpressionStatement(new BoundCallExpression(
                    new BoundSuperExpression(forwardBase) { Receiver = constructorReceiver, IsLexicalReceiver = false },
                    forwarded, TsType.Void, false))
            };
            implicitBody.AddRange(instanceInitializerStatements);
            members.Add(new BoundConstructorDeclaration(name, implicitCtor, new BoundBlockStatement(implicitBody))
                { Receiver = constructorReceiver });
        }

        // Z-D3: clase con inicializadores de instancia pero sin ctor explícito
        // y sin ancestro con ctor (ese caso lo cubre el bloque RT-12b / RT-62 de
        // arriba, que reenvía los argumentos): se sintetiza un `.ctor` que solo
        // ejecuta los inicializadores. No llama a super(). Se registra en
        // classType.Constructor para que el sistema de tipos refleje que el
        // `.ctor` existe (consecuencias: §2.3).
        if (instanceInitializerStatements.Count > 0
            && !members.Any(m => m is BoundConstructorDeclaration))
        {
            var defaultCtorSym = new MethodSymbol("constructor", TsType.Void, range);
            defaultCtorSym.IsStatic = false;
            defaultCtorSym.AccessModifier = TsAccessModifier.Public;
            classType.Constructor = new TsMethod("constructor", TsType.Void, new List<TsParameter>());
            members.Add(new BoundConstructorDeclaration(name, defaultCtorSym,
                new BoundBlockStatement(instanceInitializerStatements)) { Receiver = constructorReceiver });
        }

        var lengthAccessors = classMembers.OfType<AccessorDeclarationSyntax>().Where(x =>
            x.Name == "length" && !x.IsStatic && !x.IsPrivateName).ToArray();
        bool lengthMethod = classMembers.OfType<MethodDeclarationSyntax>().Any(x =>
            x.Name == "length" && !x.IsStatic && !x.IsPrivateName);
        var getters = lengthAccessors.Where(x => x.IsGetter).ToArray();
        var concreteGetters = members.OfType<BoundAccessorDeclaration>().Where(a =>
            a.Symbol.Name == "length" && !a.Symbol.IsStatic && !a.Symbol.IsPrivateName && a.IsGetter).ToArray();
        var lengthBaseType = baseTypeSyntax is NamedTypeSyntax lengthBase && classType.BaseType is { } baseShell &&
            IsUint8LengthLocalClass(lengthBase, baseShell) ? baseShell : null;
        Uint8BoundSlot Slot(string selector)
        {
            bool field = classMembers.OfType<FieldDeclarationSyntax>().Any(f => f.Name == selector &&
                !f.IsStatic && !f.IsPrivateName && !f.IsAbstract && f.Decorators.Count == 0);
            bool accessor = classMembers.OfType<AccessorDeclarationSyntax>().Any(a => a.Name == selector &&
                !a.IsStatic && !a.IsPrivateName);
            var syntax = classMembers.OfType<MethodDeclarationSyntax>().Where(m => m.Name == selector &&
                !m.IsStatic && !m.IsPrivateName).ToArray();
            if (accessor) return new(field, true, null);
            if (syntax.Length == 0) return new(field, false, null);
            if (syntax.Length != 1 || syntax[0] is not { Body: not null, IsAsync: false, IsAbstract: false,
                    HasNonPublicAccess: false, Parameters.Count: 0, GenericParameters.Count: 0, Decorators.Count: 0 })
                return new(field, true, null);
            var exact = members.OfType<BoundMethodDeclaration>().Where(m => m.Symbol.Name == selector &&
                !m.Symbol.IsStatic && !m.Symbol.IsPrivateName).ToArray();
            return exact.Length == 1 ? new(field, false, exact[0]) : new(field, true, null);
        }
        if (ReachesBuiltinError(classType.BaseType) && _errorOwners.Count == 0)
            _needsClassLineage = true;
        string lineageBase = classType.BaseType?.Name ?? "";
        if (lineageBase.Length == 0 && baseTypeSyntax is NamedTypeSyntax { TypeArguments.Count: > 0 } genericBase &&
            ErrorClassShell(ResolveType(genericBase)) is { } genericBaseClass)
            lineageBase = genericBaseClass.Name;
        var declaration = new BoundClassDeclaration(sym, members)
        {
            LineageBase = lineageBase,
            RedeclaredMethods = MethodsRedeclaredAsFields(classType, classMembers),
            Uint8ValueSlot = Slot("valueOf"),
            Uint8TextSlot = Slot("toString"),
            IsUint8LengthOrdinaryClass = defineSymbol && !decorated && genericParameters.Count == 0,
            Uint8LengthHasBaseSyntax = baseTypeSyntax != null,
            Uint8LengthBaseType = lengthBaseType,
            HasUint8LengthDescriptor = lengthAccessors.Length != 0 || lengthMethod,
            Uint8LengthOwnGetter = !lengthMethod && getters.Length == 1 && concreteGetters.Length == 1
                ? concreteGetters[0] : null
        };
        mathCandidate.Declaration = declaration;
        if (baseTypeSyntax is NamedTypeSyntax errorHeader && _errorHeaders.TryGetValue(errorHeader, out var errorOwner) &&
            defineSymbol && ReferenceEquals(errorOwner.Type, classType))
            errorOwner.Declaration = declaration;
        if (decorators != null)
            declaration.Decorators.AddRange(decorators.Select(decorator => BindExpression(decorator.Expression)));
        ValidateAbstractImplementation(classType, range.Start);
        ValidateAccessorRedeclarations(classType, classMembers);
        RecordClassDeclaration(name, classType, range, baseTypeSyntax, classMembers);
        if (defineSymbol && sym.IsExported)
            _exports[exportName ?? name] = sym;
        return declaration;
    }

    // RT-97: inserts the member initialization of a derived class right after its `super()`. It must
    // run exactly once whenever the constructor completes, so the call has to be the only one and a
    // statement of the body itself (as tsc requires), with no `return` before it.
    private void InitializeAfterSuper(BoundBlockStatement body, BoundReceiver receiver, ConstructorSupers supers,
        ConstructorDeclarationSyntax ctor, List<BoundNode> initialization)
    {
        int at = body.Statements.FindIndex(statement => statement is BoundExpressionStatement
        {
            Expression: BoundCallExpression { Callee: BoundSuperExpression { IsLexicalReceiver: false } super }
        } && ReferenceEquals(super.Receiver, receiver));
        if (at < 0 || supers.Calls != 1)
            _diagnostics.Error("A derived class with field initializers or parameter properties needs a single " +
                "'super(...)' call, written as a statement of the constructor body itself", ctor.Range.Start);
        else if (supers.EarlyReturn is { } early)
            _diagnostics.Error("A derived class with field initializers or parameter properties cannot return " +
                "before 'super(...)'", early);
        else
            body.Statements.InsertRange(at + 1, initialization);
    }

    private BoundNode? BindClassMember(SyntaxNode member, TsClassType classType,
        Dictionary<string, BoundNode> boundInitializers,
        List<BoundNode> instanceInitializerStatements, BoundReceiver constructorReceiver, int staticOrdinal = 0)
    {
        switch (member)
        {
            case ConstructorDeclarationSyntax ctor:
            {
                var ctorSym = new MethodSymbol("constructor", TsType.Void, ctor.Range);
                ctorSym.IsStatic = false;
                ctorSym.AccessModifier = TsAccessModifier.Public;

                foreach (var p in ctor.Parameters)
                {
                    var paramSym = CreateParameterSymbol(p);
                    var paramType = paramSym.Type;
                    ctorSym.Parameters.Add(paramSym);

                    // `constructor(private x: T)` also declares field x.
                    if (p.IsPropertyParameter)
                        classType.Fields[p.Name] = new TsField(p.Name, paramType);
                }

                var ctorMethod = new TsMethod("constructor", TsType.Void,
                    ctorSym.Parameters.Select(CreateTypeParameter).ToList());
                classType.Constructor = ctorMethod;

                _symbolTable.PushScope();
                _functionDepth++; _hoistedBodyDepths.Add(_functionDepth);
                var previousReceiver = EnterReceiver(constructorReceiver);
                using var promiseMask = new PromiseValueMask(this, ctorSym.Parameters.Any(p => p.Name == PromiseValueName));
                foreach (var p in ctorSym.Parameters)
                    DefineWithDepth(p);
                // A parameter default runs before `super(...)`: there is no `super` to call yet.
                _superHomes.Remove(constructorReceiver);
                BindParameterDefaultValues(ctor.Parameters, ctorSym.Parameters);
                AllowSuper(constructorReceiver);
                var prevReturnType = _currentFunctionReturnType;
                _currentFunctionReturnType = TsType.Void;
                _inConstructor = true;
                var outerSupers = _constructorSupers;
                var supers = _constructorSupers = new ConstructorSupers(constructorReceiver, _functionDepth);
                var body = BindBodyWithInt64ReturnProvenance(ctor.Body, null, TsType.Void);
                _constructorSupers = outerSupers;
                BoundCallExpression? errorInitializer = null;
                if (_errorConstructors.TryGetValue(ctor, out var errorOwner) &&
                    ReferenceEquals(classType, errorOwner.Type))
                {
                    if (body is BoundBlockStatement
                        {
                            Statements:
                            [BoundExpressionStatement { Expression: BoundCallExpression
                             { Callee: BoundSuperExpression { IsLexicalReceiver: false } boundSuper,
                               Arguments: [var boundArgument] } candidate }, ..]
                        } &&
                        ReferenceEquals(candidate, errorOwner.BoundInitializerSite) &&
                        ReferenceEquals(boundSuper.Receiver, constructorReceiver) &&
                        ReferenceEquals(boundSuper.BaseClass, errorOwner.Base) &&
                        ReferenceEquals(candidate.Type, TsType.Void) &&
                        (errorOwner.InitializerSyntax!.Arguments[0] switch
                        {
                            LiteralExpressionSyntax => boundArgument is BoundLiteralExpression { Value: string },
                            IdentifierExpressionSyntax => ctorSym.Parameters is [var parameter] &&
                                ReferenceEquals(parameter.Type, TsType.String) &&
                                boundArgument is BoundVariableExpression reference &&
                                ReferenceEquals(reference.Symbol, parameter) && ReferenceEquals(reference.Type, TsType.String),
                            _ => false
                        }))
                        errorInitializer = candidate;
                    else
                        ErrorSubclass("super argument must be a plain literal or this constructor's exact string parameter", ctor);
                }
                _currentFunctionReturnType = prevReturnType;
                RestoreReceiver(previousReceiver);
                _hoistedBodyDepths.RemoveAt(_hoistedBodyDepths.Count - 1); _functionDepth--;
                _symbolTable.PopScope();

                var propertyAssignments = new List<BoundNode>();
                for (int i = 0; i < ctor.Parameters.Count; i++)
                {
                    var p = ctor.Parameters[i];
                    if (!p.IsPropertyParameter)
                        continue;
                    var paramSym = ctorSym.Parameters[i];
                    propertyAssignments.Add(new BoundExpressionStatement(
                        new BoundAssignmentExpression(
                            new BoundMemberAccessExpression(
                                new BoundThisExpression(classType) { Receiver = constructorReceiver },
                                new FieldSymbol(p.Name, paramSym.Type, p.Range)),
                            new BoundVariableExpression(paramSym))));
                }

                if (instanceInitializerStatements.Count + propertyAssignments.Count > 0)
                {
                    if (_declaredSuperHome != null && supers.Calls > 0)
                        // RT-97: a derived class initializes its own members when `super()` returns,
                        // in the order of the JavaScript tsc emits for ES2020.
                        InitializeAfterSuper((BoundBlockStatement)body!, constructorReceiver, supers, ctor,
                            [.. propertyAssignments, .. instanceInitializerStatements]);
                    else
                    {
                        // Z-D2: parameter properties, then the initializers in declaration order,
                        // then the user body.
                        ((BoundBlockStatement)body!).Statements.InsertRange(0, instanceInitializerStatements);
                        if (propertyAssignments.Count > 0)
                            body = new BoundBlockStatement([.. propertyAssignments, body]);
                    }
                }

                var boundConstructor = new BoundConstructorDeclaration(classType.Name, ctorSym, body!) { Receiver = constructorReceiver };
                if (errorInitializer != null)
                {
                    errorOwner!.Constructor = boundConstructor;
                    errorOwner.Initializer = errorInitializer;
                }
                return boundConstructor;
            }

            case FieldDeclarationSyntax field:
            {
                var fieldType = ResolveType(field.TypeAnnotation);
                var fieldSym = new FieldSymbol(field.Name, fieldType, field.Range)
                {
                    IsReadonly = field.IsReadonly,
                    IsStatic = field.IsStatic,
                    IsAbstract = field.IsAbstract,
                    IsPrivateName = field.IsPrivateName,
                    RuntimeName = GetRuntimeFieldName(classType.Name, field.Name, field.IsPrivateName)
                };
                classType.Fields[field.Name] = new TsField(field.Name, fieldType)
                {
                    IsReadonly = field.IsReadonly,
                    IsStatic = field.IsStatic,
                    IsAbstract = field.IsAbstract,
                    IsPrivateName = field.IsPrivateName,
                    RuntimeName = fieldSym.RuntimeName
                };
                var boundField = new BoundFieldInitializer(classType.Name, fieldSym);
                if (boundInitializers.TryGetValue(field.Name, out var preboundInitializer))
                    boundField.Initializer = preboundInitializer;
                boundField.Decorators.AddRange(field.Decorators.Select(decorator => BindExpression(decorator.Expression)));
                return boundField;
            }

            case MethodDeclarationSyntax method:
            {
                PushTypeParameters(method.GenericParameters);
                var declaredMethodType = ResolveType(method.ReturnType) ?? TsType.Void;
                var methodType = NormalizeFunctionReturnType(declaredMethodType, method.IsAsync);
                var methodSym = new MethodSymbol(method.Name, methodType, method.Range)
                {
                    IsAsync = method.IsAsync,
                    IsStatic = method.IsStatic,
                    IsAbstract = method.IsAbstract,
                    IsPrivateName = method.IsPrivateName,
                    HasManagedBody = method.Body != null,
                    RuntimeName = GetRuntimeMemberName(classType.Name, method.Name, method.IsPrivateName)
                };
                methodSym.TypeParameters.AddRange(method.GenericParameters.Select(CreateTypeParameterType));

                foreach (var p in method.Parameters)
                {
                    var paramSym = CreateParameterSymbol(p);
                    methodSym.Parameters.Add(paramSym);
                }

                var tsMethod = new TsMethod(method.Name, methodType,
                    methodSym.Parameters.Select(CreateTypeParameter).ToList())
                {
                    IsAsync = method.IsAsync,
                    IsStatic = method.IsStatic,
                    IsAbstract = method.IsAbstract,
                    HasManagedBody = method.Body != null,
                    IsOptionalSignature = method.IsOptional,
                    ManagedDeclaration = method,
                    IsPrivateName = method.IsPrivateName,
                    RuntimeName = methodSym.RuntimeName
                };
                tsMethod.TypeParameters.AddRange(methodSym.TypeParameters.Select(CloneTypeParameter));
                ValidateOverride(classType, methodSym, method.Range.Start);
                classType.Methods[method.Name] = tsMethod;

                if (method.IsAbstract)
                {
                    if (method.Body != null)
                        _diagnostics.Error("Abstract methods cannot have an implementation", method.Range.Start);
                    PopTypeParameters();
                    return null;
                }

                if (method.Body != null)
                {
                    _symbolTable.PushScope();
                    _functionDepth++; _hoistedBodyDepths.Add(_functionDepth);
                    var receiver = NewReceiver(method.IsStatic ? BoundReceiverKind.ClassPhantom : BoundReceiverKind.InstanceMethod,
                        classType, method.Range, _functionDepth);
                    if (!method.IsStatic)
                        AllowSuper(receiver);
                    var previousReceiver = EnterReceiver(receiver);
                    BoundNode? body;
                    using (new PromiseValueMask(this, methodSym.Parameters.Any(p => p.Name == PromiseValueName)))
                    {
                        foreach (var p in methodSym.Parameters)
                            DefineWithDepth(p);
                        BindParameterDefaultValues(method.Parameters, methodSym.Parameters);
                        var prevReturnType = _currentFunctionReturnType;
                        var prevIsAsync = _currentFunctionIsAsync;
                        _currentFunctionIsAsync = method.IsAsync;
                        _currentFunctionReturnType = BodyReturnType(methodType, method.IsAsync);
                        body = BindBodyWithInt64ReturnProvenance(method.Body, method.ReturnType, methodType);
                        _currentFunctionReturnType = prevReturnType;
                        _currentFunctionIsAsync = prevIsAsync;
                    }
                    RestoreReceiver(previousReceiver);
                    _hoistedBodyDepths.RemoveAt(_hoistedBodyDepths.Count - 1); _functionDepth--;
                    _symbolTable.PopScope();
                    PopTypeParameters();
                    var boundMethod = new BoundMethodDeclaration(classType.Name, methodSym, body!)
                    {
                        Receiver = receiver,
                        TypedDotDeclaration = FindTypedDot(classType, method.Name, method),
                        IsDeclaredMathHook = receiver.Kind == BoundReceiverKind.InstanceMethod &&
                            methodSym.AccessModifier == TsAccessModifier.Public && !method.HasNonPublicAccess &&
                            !methodSym.IsStatic && !methodSym.IsAsync && !methodSym.IsAbstract &&
                            !methodSym.IsPrivateName && method.Decorators.Count == 0 &&
                            (methodSym.Name is "valueOf" or "toString") && methodSym.RuntimeName == methodSym.Name
                    };
                    boundMethod.Decorators.AddRange(method.Decorators.Select(decorator => BindExpression(decorator.Expression)));
                    return boundMethod;
                }
                PopTypeParameters();
                return null;
            }

            case AccessorDeclarationSyntax accessor:
            {
                var accessorType = accessor.IsGetter
                    ? ResolveType(accessor.TypeAnnotation) ?? TsType.Any
                    : accessor.Parameter != null ? CreateParameterSymbol(accessor.Parameter).Type : TsType.Any;
                var propSym = new PropertySymbol(accessor.Name, accessorType, accessor.Range)
                {
                    IsStatic = accessor.IsStatic,
                    IsAbstract = accessor.IsAbstract,
                    IsPrivateName = accessor.IsPrivateName,
                    HasGetter = accessor.IsGetter,
                    HasSetter = !accessor.IsGetter,
                    GetterName = accessor.IsGetter ? AccessorFunctionName(classType.Name, accessor, getter: true) : null,
                    SetterName = accessor.IsGetter ? null : AccessorFunctionName(classType.Name, accessor, getter: false),
                    RuntimeName = GetRuntimeFieldName(classType.Name, accessor.Name, accessor.IsPrivateName),
                    DeclaringClassName = classType.Name
                };

                if (!classType.Properties.TryGetValue(accessor.Name, out var tsProperty))
                {
                    tsProperty = new TsProperty(accessor.Name, accessorType)
                    {
                        IsStatic = accessor.IsStatic,
                        IsAbstract = accessor.IsAbstract,
                        IsPrivateName = accessor.IsPrivateName,
                        RuntimeName = propSym.RuntimeName,
                        DeclaringClassName = classType.Name
                    };
                    classType.Properties[accessor.Name] = tsProperty;
                }
                if (accessor.IsGetter)
                {
                    tsProperty.HasGetter = true;
                    tsProperty.GetterName = propSym.GetterName;
                }
                else
                {
                    tsProperty.HasSetter = true;
                    tsProperty.SetterName = propSym.SetterName;
                }

                if (accessor.IsAbstract)
                {
                    if (accessor.Body != null)
                        _diagnostics.Error("Abstract accessors cannot have an implementation", accessor.Range.Start);
                    return null;
                }

                if (accessor.Body == null)
                    return null;

                _symbolTable.PushScope();
                _functionDepth++; _hoistedBodyDepths.Add(_functionDepth);
                var receiver = NewReceiver(BoundReceiverKind.ClassPhantom, classType, accessor.Range, _functionDepth);
                if (!accessor.IsStatic)
                    AllowSuper(receiver);
                var previousReceiver = EnterReceiver(receiver);
                ParameterSymbol? paramSym = null;
                BoundNode? body;
                using (new PromiseValueMask(this, !accessor.IsGetter && accessor.Parameter?.Name == PromiseValueName))
                {
                    if (!accessor.IsGetter && accessor.Parameter != null)
                    {
                        paramSym = CreateParameterSymbol(accessor.Parameter);
                        DefineWithDepth(paramSym);
                        BindParameterDefaultValues([accessor.Parameter], [paramSym]);
                    }
                    var prevReturnType = _currentFunctionReturnType;
                    _currentFunctionReturnType = accessor.IsGetter ? BodyReturnType(accessorType, isAsync: false) : TsType.Void;
                    body = BindBodyWithInt64ReturnProvenance(accessor.Body,
                        accessor.IsGetter ? accessor.TypeAnnotation : null, accessorType);
                    _currentFunctionReturnType = prevReturnType;
                }
                RestoreReceiver(previousReceiver);
                _hoistedBodyDepths.RemoveAt(_hoistedBodyDepths.Count - 1); _functionDepth--;
                _symbolTable.PopScope();
                var boundAccessor = new BoundAccessorDeclaration(classType.Name, propSym, accessor.IsGetter, paramSym, body!)
                {
                    Receiver = receiver,
                    TypedDotDeclaration = FindTypedDot(classType, accessor.Name, accessor)
                };
                boundAccessor.Decorators.AddRange(accessor.Decorators.Select(decorator => BindExpression(decorator.Expression)));
                return boundAccessor;
            }

            case StaticBlockSyntax staticBlock:
            {
                _symbolTable.PushScope();
                _functionDepth++; _hoistedBodyDepths.Add(_functionDepth);
                var prevReturnType = _currentFunctionReturnType;
                _currentFunctionReturnType = TsType.Void;
                var previousReceiver = EnterReceiver(AbsentReceiver);
                var body = BindBodyWithInt64ReturnProvenance(staticBlock.Body, null, TsType.Void);
                RestoreReceiver(previousReceiver);
                _currentFunctionReturnType = prevReturnType;
                _hoistedBodyDepths.RemoveAt(_hoistedBodyDepths.Count - 1); _functionDepth--;
                _symbolTable.PopScope();
                return new BoundStaticBlock(classType.Name, staticOrdinal, body!);
            }

            case IndexSignatureSyntax indexSignature:
            {
                classType.IndexSignatures.Add(new TsIndexSignature(
                    ResolveType(indexSignature.KeyType),
                    ResolveType(indexSignature.ValueType))
                {
                    IsReadonly = indexSignature.IsReadonly
                });
                return null;
            }

            case PropertyDeclarationSyntax prop:
            {
                var propType = ResolveType(prop.TypeAnnotation);
                var propSym = new PropertySymbol(prop.Name, propType, prop.Range);
                _symbolTable.Define(propSym);

                classType.Properties[prop.Name] = new TsProperty(prop.Name, propType);
                return null;
            }

            default:
                return null;
        }
    }

    private void RegisterTypeAliasExport(TypeAliasDeclarationSyntax alias)
    {
        if (!IsExported(alias))
            return;

        _exports[GetExportName(alias, alias.Name)] = CreateTypeAliasSymbol(alias, isExported: true);
    }

    private TypeAliasSymbol CreateTypeAliasSymbol(TypeAliasDeclarationSyntax alias, bool? isExported = null)
    {
        var resolved = alias.GenericParameters.Count > 0
            ? TsType.Any
            : ResolveNamedType(new NamedTypeSyntax(alias.Name, alias.Range));

        return new TypeAliasSymbol(alias.Name, resolved, alias.Range)
        {
            IsExported = isExported ?? IsExported(alias),
            Declaration = alias
        };
    }

    private void ValidateAbstractImplementation(TsClassType classType, SourceLocation location)
    {
        if (classType.IsAbstract || classType.BaseType == null)
            return;

        for (var current = classType.BaseType; current != null; current = current.BaseType)
        {
            foreach (var method in current.Methods.Values.Where(m => m.IsAbstract))
            {
                if (!classType.Methods.TryGetValue(method.Name, out var implementation) || implementation.IsAbstract)
                    _diagnostics.Error($"Class '{classType.Name}' must implement abstract method '{method.Name}'", location);
            }

            foreach (var property in current.Properties.Values.Where(p => p.IsAbstract))
            {
                if (!classType.Properties.TryGetValue(property.Name, out var implementation) || implementation.IsAbstract)
                    _diagnostics.Error($"Class '{classType.Name}' must implement abstract property '{property.Name}'", location);
            }
        }
    }

    private void ValidateOverride(TsClassType classType, MethodSymbol method, SourceLocation location)
    {
        for (var baseType = classType.BaseType; baseType != null; baseType = baseType.BaseType)
        {
            if (!baseType.Methods.TryGetValue(method.Name, out var inherited))
                continue;

            if (!method.Type.Equals(inherited.ReturnType))
            {
                _diagnostics.Error(
                    $"Method '{method.Name}' must return '{inherited.ReturnType}' to override inherited method",
                    location, DiagnosticCode.TS2013);
            }

            if (method.Parameters.Count != inherited.Parameters.Count)
            {
                _diagnostics.Error(
                    $"Method '{method.Name}' must have {inherited.Parameters.Count} parameter(s) to override inherited method",
                    location, DiagnosticCode.TS2014);
                return;
            }

            for (int i = 0; i < method.Parameters.Count; i++)
            {
                if (!method.Parameters[i].Type.Equals(inherited.Parameters[i].Type))
                {
                    _diagnostics.Error(
                        $"Parameter {i + 1} of method '{method.Name}' must have type '{inherited.Parameters[i].Type}' to override inherited method",
                        location, DiagnosticCode.TS2015);
                }
            }

            return;
        }
    }

    // `interface B extends A, C<T>`: records the bases on the type (member lookup, keys and
    // assignability already walk ExtendedInterfaces). Cycles and non-interface bases are diagnosed
    // and the offending edge is dropped so every walk stays finite.
    // `open?(c): R` is an optional function-typed property: absent in a literal is fine, calls need `?.()`.
    private static TsProperty OptionalMethodProperty(TsMethod method) =>
        new(method.Name, new TsNullableType(new TsFunctionType(method.Parameters, method.ReturnType)));

    private void ResolveExtendedInterfaces(InterfaceDeclarationSyntax iface, TsInterfaceType ifaceType)
    {
        if (iface.ExtendedInterfaces.Count == 0 || !_resolvedInterfaceExtends.Add(iface))
            return;
        foreach (var baseSyntax in iface.ExtendedInterfaces)
        {
            var resolved = ResolveType(baseSyntax);
            var baseInterface = (resolved is TsGenericType generic ? generic.Definition : resolved) as TsInterfaceType;
            if (baseInterface == null)
            {
                _diagnostics.Error($"An interface can only extend an interface; '{resolved.Name}' is not one",
                    baseSyntax.Range.Start);
                continue;
            }
            if (ReferenceEquals(baseInterface, ifaceType) || InterfaceExtends(baseInterface, ifaceType))
            {
                _diagnostics.Error($"Interface '{iface.Name}' circularly extends itself", baseSyntax.Range.Start);
                continue;
            }
            // RT-38: keep the reference with its type arguments (TsGenericType) so inherited members can be substituted;
            // identical references (by name, arguments included) dedupe, differing ones on the same definition are diagnosed later.
            var baseEntry = resolved is TsGenericType ? resolved : baseInterface;
            if (!ifaceType.ExtendedInterfaces.Contains(baseEntry))
                ifaceType.ExtendedInterfaces.Add(baseEntry);
        }
    }

    private static bool InterfaceExtends(TsInterfaceType candidate, TsInterfaceType target)
    {
        foreach (var entry in candidate.ExtendedInterfaces)
            if (TsInterfaceType.TryUnwrapBase(entry, out var extended, out _) &&
                (ReferenceEquals(extended, target) || InterfaceExtends(extended, target)))
                return true;
        return false;
    }

    // RT-38: `interface X extends A<string>, B` where A is reached again through another path with different arguments.
    private readonly HashSet<TsInterfaceType> _diamondChecked = new(ReferenceEqualityComparer.Instance);

    private void CheckConflictingBaseArguments(InterfaceDeclarationSyntax iface, TsInterfaceType ifaceType)
    {
        if (ifaceType.ExtendedInterfaces.Count == 0 || !_diamondChecked.Add(ifaceType))
            return;
        var reached = new List<(TsInterfaceType Definition, string Arguments)>();
        void Walk(TsInterfaceType current, IReadOnlyDictionary<string, TsType> map)
        {
            foreach (var entry in current.ExtendedInterfaces)
            {
                if (!TsInterfaceType.TryUnwrapBase(entry, out var definition, out var arguments)) continue;
                var baseMap = TsInterfaceType.BaseMap(definition, arguments, map);
                var text = string.Join(", ", definition.TypeParameters.Select(p => baseMap.TryGetValue(p.Name, out var t) ? t.Name : p.Name));
                reached.Add((definition, text));
                Walk(definition, baseMap);
            }
        }
        Walk(ifaceType, new Dictionary<string, TsType>());
        foreach (var group in reached.GroupBy(r => r.Definition, ReferenceEqualityComparer.Instance))
        {
            var distinct = group.Select(r => r.Arguments).Distinct(StringComparer.Ordinal).ToList();
            if (distinct.Count < 2) continue;
            var definition = (TsInterfaceType)group.Key;
            _diagnostics.Error($"Interface '{iface.Name}' cannot simultaneously extend types '{definition.Name}<{distinct[0]}>' and '{definition.Name}<{distinct[1]}>'",
                iface.Range.Start);
            return;
        }
    }

    private BoundInterfaceDeclaration BindInterface(InterfaceDeclarationSyntax iface)
    {
        if (!_interfaceTypes.TryGetValue(iface.Name, out var ifaceType))
        {
            ifaceType = new TsInterfaceType(iface.Name);
            _interfaceTypes[iface.Name] = ifaceType;
        }

        var sym = new InterfaceSymbol(iface.Name, ifaceType, iface.Range)
        {
            IsExported = iface.Modifiers.Any(m => m.Token.Kind == TokenKind.ExportKeyword)
        };

        _symbolTable.Define(sym);
        PushTypeParameters(iface.GenericParameters);
        ResolveExtendedInterfaces(iface, ifaceType);
        CheckConflictingBaseArguments(iface, ifaceType);

        foreach (var member in iface.Members)
        {
            if (member is FieldDeclarationSyntax field)
            {
                var fieldType = ResolveType(field.TypeAnnotation);
                ifaceType.Properties[field.Name] = new TsProperty(field.Name, fieldType)
                {
                    IsReadonly = field.IsReadonly
                };
            }
            else if (member is MethodDeclarationSyntax method)
            {
                PushTypeParameters(method.GenericParameters);
                var returnType = ResolveType(method.ReturnType) ?? TsType.Void;
                var tsMethod = new TsMethod(method.Name, returnType,
                    method.Parameters.Select(CreateTypeParameter).ToList());
                tsMethod.TypeParameters.AddRange(method.GenericParameters.Select(CreateTypeParameterType));
                if (method.IsOptional)
                    ifaceType.Properties[method.Name] = OptionalMethodProperty(tsMethod);
                else
                    ifaceType.Methods[method.Name] = tsMethod;
                PopTypeParameters();
            }
        }

        PopTypeParameters();
        if (sym.IsExported)
            _exports[GetExportName(iface, iface.Name)] = sym;
        return new BoundInterfaceDeclaration(sym);
    }

    private BoundEnumDeclaration BindEnum(EnumDeclarationSyntax en, bool allowLocalValueReads = false)
    {
        if (!_enumTypes.TryGetValue(en.Name, out var enumType))
            enumType = new TsEnumType(en.Name);
        var ordinals = TryGetNumericEnumOrdinals(en);
        if (ordinals != null)
        {
            foreach (var (name, ordinal) in ordinals)
                enumType.Members[name] = new TsEnumMember(name, ordinal);
        }

        _enumTypes[en.Name] = enumType;
        var sym = new EnumSymbol(en.Name, enumType, en.Range)
        {
            IsExported = en.Modifiers.Any(m => m.Token.Kind == TokenKind.ExportKeyword)
        };

        _symbolTable.Define(sym);
        if (sym.IsExported)
            _exports[GetExportName(en, en.Name)] = sym;
        if (allowLocalValueReads && ordinals != null && !en.HasNonOrdinarySourcePrefix &&
            !en.Modifiers.Any(m => m.Token.Kind is TokenKind.ExportKeyword or TokenKind.DefaultKeyword))
            _numericEnumMembers.Add(sym, ordinals);
        return new BoundEnumDeclaration(sym);
    }

    private static Dictionary<string, int>? TryGetNumericEnumOrdinals(EnumDeclarationSyntax en)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        long next = 0;
        foreach (var member in en.Members)
        {
            if (member.Value != null)
            {
                if (member.Value is not LiteralExpressionSyntax
                    { Token: { Kind: TokenKind.IntegerLiteral, Value: long ordinal, Text: var spelling } } ||
                    !IsPlainDecimalEnumOrdinal(spelling))
                    return null;
                next = ordinal;
            }
            if (next is < 0 or > int.MaxValue || !result.TryAdd(member.Name, checked((int)next)))
                return null;
            next++;
        }
        return result;
    }

    private static bool IsPlainDecimalEnumOrdinal(string text)
    {
        if (text == "0") return true;
        if (text.Length == 0 || text[0] is < '1' or > '9') return false;
        foreach (char digit in text.AsSpan(1))
            if (digit is < '0' or > '9') return false;
        return true;
    }

    private BoundNode? BindImport(ImportDeclarationSyntax import)
    {
        if (!_importedSymbols.TryGetValue(import.ModulePath, out var symbols))
        {
            _diagnostics.Warning(
                $"Imported module '{import.ModulePath}' not available for type checking",
                import.Range.Start, DiagnosticCode.TS3002);
            return new BoundImportDeclaration(import.ModulePath, import.NamedImports.Select(n => n.Name).ToList());
        }

        if (import.IsWildcard)
        {
            var wildcardName = import.NamedImports.FirstOrDefault()?.Alias;
            if (wildcardName != null)
            {
                foreach (var (name, symbol) in symbols)
                {
                    var alias = CreateImportAlias(symbol, $"{wildcardName}.{name}", import.Range);
                    RegisterImportedType(alias);
                    if (!import.IsTypeOnly)
                        _symbolTable.Define(alias);
                }
                // `import * as m` binds the namespace itself; `m.x` is resolved
                // statically to the exported symbol (see BindNamespaceMember).
                if (!import.IsTypeOnly)
                    _symbolTable.Define(new ModuleSymbol(wildcardName, import.ModulePath, import.Range));
            }
            return new BoundImportDeclaration(import.ModulePath, import.NamedImports.Select(n => n.Name).ToList());
        }

        if (import.DefaultImport != null)
        {
            ImportOneSymbol(import, "default", import.DefaultImport, import.Range);
        }

        foreach (var namedImport in import.NamedImports)
        {
            ImportOneSymbol(import, namedImport.Name, namedImport.Alias ?? namedImport.Name, namedImport.Range);
        }

        return new BoundImportDeclaration(import.ModulePath, import.NamedImports.Select(n => n.Name).ToList());
    }

    private void ImportOneSymbol(ImportDeclarationSyntax import, string exportedName, string localName, SourceRange range)
    {
        if (!_importedSymbols.TryGetValue(import.ModulePath, out var symbols) ||
            !symbols.TryGetValue(exportedName, out var importedSymbol))
        {
            _diagnostics.Error(
                $"'{exportedName}' is not exported from module '{import.ModulePath}'",
                range.Start, DiagnosticCode.TS2012);
            return;
        }

        var sym = localName == importedSymbol.Name && importedSymbol is not FunctionSymbol { OwnerModuleId: not null }
            ? importedSymbol
            : CreateImportAlias(importedSymbol, localName, range);
        RegisterImportedType(sym);
        if (!import.IsTypeOnly)
            _symbolTable.Define(sym);
    }

    private void RegisterImportedType(Symbol symbol)
    {
        switch (symbol)
        {
            case ClassSymbol cls:
                _classTypes[cls.Name] = cls.ClassType;
                RememberRecordClassDeclaration(cls.Name, cls.ClassType);
                break;
            case InterfaceSymbol iface:
                _interfaceTypes[iface.Name] = iface.InterfaceType;
                break;
            case EnumSymbol en:
                _enumTypes[en.Name] = en.EnumType;
                break;
            case TypeAliasSymbol alias:
                if (alias.Declaration?.GenericParameters.Count > 0)
                    _typeAliasDeclarations[alias.Name] = alias.Declaration;
                else
                    _typeAliases[alias.Name] = alias.AliasedType;
                break;
        }
    }

    private static bool IsExported(DeclarationSyntax declaration) =>
        declaration.Modifiers.Any(m => m.Token.Kind == TokenKind.ExportKeyword);

    private static bool IsDefaultExport(DeclarationSyntax declaration) =>
        declaration.Modifiers.Any(m => m.Token.Kind == TokenKind.DefaultKeyword);

    private static string GetExportName(DeclarationSyntax declaration, string fallback) =>
        IsDefaultExport(declaration) ? "default" : fallback;

    private static Symbol CreateImportAlias(Symbol symbol, string alias, SourceRange location)
    {
        return symbol switch
        {
            FunctionSymbol function => CopyFunction(function, alias, location),
            ClassSymbol cls => new ClassSymbol(alias, cls.ClassType, location) { IsExported = cls.IsExported },
            InterfaceSymbol iface => new InterfaceSymbol(alias, iface.InterfaceType, location) { IsExported = iface.IsExported },
            EnumSymbol en => new EnumSymbol(alias, en.EnumType, location) { IsExported = en.IsExported },
            TypeAliasSymbol typeAlias => new TypeAliasSymbol(alias, typeAlias.AliasedType, location)
            {
                IsExported = typeAlias.IsExported,
                Declaration = typeAlias.Declaration
            },
            LocalSymbol local => new LocalSymbol(alias, local.Type, location, local.IsConst)
            {
                IsExported = local.IsExported,
                ConstantInitializer = local.ConstantInitializer,
                IsModuleScoped = local.IsModuleScoped,
                ModuleName = local.ModuleName,
                RuntimeName = local.RuntimeName ?? local.Name
            },
            _ => new LocalSymbol(alias, symbol.Type, location)
        };
    }

    // An imported function is called through the exporter's module-qualified
    // operand so the linker can find it even when several modules declare
    // the same function name; a copy of a copy keeps the original qualification.
    private static string QualifiedImportTarget(FunctionSymbol source)
    {
        var target = source.TargetName ?? source.Name;
        if (source.OwnerModuleId == null || ImportedFunctionOperand.TryParse(target, out _, out _))
            return target;
        return ImportedFunctionOperand.Qualify(source.OwnerModuleId, target);
    }

    private static FunctionSymbol CopyFunction(FunctionSymbol source, string name, SourceRange location)
    {
        var copy = new FunctionSymbol(name, source.Type, location)
        {
            IsAsync = source.IsAsync,
            IsGenerator = source.IsGenerator,
            IsExported = source.IsExported,
            TargetName = QualifiedImportTarget(source),
            OwnerModuleId = source.OwnerModuleId,
            TypePredicateParameterName = source.TypePredicateParameterName,
            TypePredicateTargetType = source.TypePredicateTargetType,
            AssertionParameterName = source.AssertionParameterName,
            AssertionTargetType = source.AssertionTargetType
        };
        copy.Overloads.AddRange(source.Overloads);
        foreach (var parameter in source.Parameters)
        {
            copy.Parameters.Add(new ParameterSymbol(parameter.Name, parameter.Type, parameter.Location)
            {
                HasDefault = parameter.HasDefault,
                DefaultValue = parameter.DefaultValue,
                DefaultExpression = parameter.DefaultExpression,
                IsTypeInferred = parameter.IsTypeInferred,
                IsCaptured = parameter.IsCaptured,
                IsRest = parameter.IsRest
            });
        }
        copy.TypeParameters.AddRange(source.TypeParameters.Select(CloneTypeParameter));
        return copy;
    }

    // Statements
    private BoundNode BindStatement(SyntaxNode stmt)
    {
        return stmt switch
        {
            BlockStatementSyntax block => BindBlock(block),
            VariableDeclarationSyntax varDecl => BindVariableDeclaration(varDecl),
            ReturnStatementSyntax ret => BindReturn(ret),
            YieldStatementSyntax yield => BindYield(yield),
            IfStatementSyntax ifStmt => BindIf(ifStmt),
            SwitchStatementSyntax switchStmt => BindSwitch(switchStmt),
            WhileStatementSyntax whileStmt => BindWhile(whileStmt),
            DoWhileStatementSyntax doWhileStmt => BindDoWhile(doWhileStmt),
            ForStatementSyntax forStmt => BindFor(forStmt),
            BreakStatementSyntax breakStmt => BindBreak(breakStmt),
            ContinueStatementSyntax continueStmt => BindContinue(continueStmt),
            ThrowStatementSyntax throwStmt => BindThrow(throwStmt),
            TryStatementSyntax tryStmt => BindTry(tryStmt),
            ForOfStatementSyntax forOf => BindForOf(forOf),
            ForInStatementSyntax forIn => BindForIn(forIn),
            LabelledStatementSyntax labelled => BindLabelled(labelled),
            // RT-57: a local overload signature is only a hoisted signature (DeclareFunctionSignature); it has no body to emit.
            FunctionDeclarationSyntax { IsOverloadSignature: true } => new BoundBlockStatement(new List<BoundNode>()),
            FunctionDeclarationSyntax nestedFunc => BindFunction(nestedFunc),
            ClassDeclarationSyntax cls => BindClass(cls),
            VariableDeclarationListSyntax varList => new BoundBlockStatement(
                varList.Declarations.Select(d => BindVariableDeclaration(d)).ToList()),
            DestructuringVariableDeclarationSyntax destructuring => BindDestructuringVariableDeclaration(destructuring),
            ExpressionStatementSyntax exprStmt => BindExpressionStatement(exprStmt),
            _ => throw new InvalidOperationException($"Unexpected statement type: {stmt.NodeType}")
        };
    }

    private BoundBlockStatement BindBlock(BlockStatementSyntax block)
    {
        _symbolTable.PushScope();
        _blockRecordClasses.Add(null);
        var originalNarrowedTypes = new List<SymbolNarrowSave>();
        int narrowScopeBase = _memberAccessNarrowingScopes.Count;
        bool outerLexicalTextEncoder = _pendingLexicalTextEncoder;
        _pendingLexicalTextEncoder |= block.Statements.Any(DeclaresTextEncoderValue);
        using var promiseMask = new PromiseValueMask(this, block.Statements.Any(OwnsPromiseValue));
        if (_errorHeritageRelevant)
            _errorPendingLexical.Push(block.Statements.SelectMany(ErrorDeclaredBindings).ToHashSet(StringComparer.Ordinal));

        try
        {
            // AG: las clases locales se izan como las de nivel superior (pase 1 de
            // Bind, Binder.cs:275-277): primero las cáscaras y luego los miembros,
            // ANTES de izar las firmas de funciones, para que `getO(): O` resuelva
            // contra la instancia canónica de `_classTypes` y no contra una
            // instancia fresca sin poblar (ResolveNamedType, cola en :5835).
            foreach (var localClass in block.Statements.OfType<ClassDeclarationSyntax>())
                PreDeclareTypeShell(localClass);
            foreach (var localClass in block.Statements.OfType<ClassDeclarationSyntax>())
                PreDeclareTypeMembers(localClass);

            // Nested function declarations hoist within their block.
            CheckOverloadImplementations(block.Statements.OfType<FunctionDeclarationSyntax>());
            foreach (var nested in block.Statements.OfType<FunctionDeclarationSyntax>())
                DeclareFunctionSignature(nested);

            RegisterLambdaPositions(block.Statements);
            // `let f = () => ...` names are in scope for the whole block, so the
            // arrows can call themselves and each other (checked at call time).
            foreach (var statement in block.Statements)
            {
                if (statement is VariableDeclarationSyntax lambdaVariable)
                    PredeclareLambdaVariable(lambdaVariable);
                else if (statement is VariableDeclarationListSyntax lambdaVariables)
                    foreach (var declaration in lambdaVariables.Declarations)
                        PredeclareLambdaVariable(declaration);
            }

            var statements = new List<BoundNode>();
            foreach (var stmt in block.Statements)
            {
                var bound = BindStatement(stmt);
                statements.Add(bound);
                ApplyGuardNarrowingForFollowingStatements(stmt, bound, originalNarrowedTypes);
                ApplyAssertionNarrowingForFollowingStatements(stmt, originalNarrowedTypes);
            }
            return new BoundBlockStatement(statements);
        }
        finally
        {
            // Guard narrowings made by statements of this block end with it.
            while (_memberAccessNarrowingScopes.Count > narrowScopeBase)
                _memberAccessNarrowingScopes.Pop();
            for (int i = originalNarrowedTypes.Count - 1; i >= 0; i--)
                RestoreSymbol(originalNarrowedTypes[i]);
            _pendingLexicalTextEncoder = outerLexicalTextEncoder;
            if (_errorHeritageRelevant)
                _errorPendingLexical.Pop();
            _blockRecordClasses.RemoveAt(_blockRecordClasses.Count - 1);
            _symbolTable.PopScope();
        }
    }

    // After `if (cond) <exits>` the rest of the block runs only when cond was
    // false (and after `if (cond) {...} else <exits>`, only when it was true).
    // Symbol narrowings are undone when the block ends; member-path narrowings
    // live in a scope that BindBlock pops at the same point.
    private void ApplyGuardNarrowingForFollowingStatements(
        SyntaxNode statement,
        BoundNode bound,
        List<SymbolNarrowSave> originalTypes)
    {
        if (statement is not IfStatementSyntax ifStmt ||
            bound is not BoundIfStatement boundIf)
        {
            return;
        }

        bool thenExits = DefinitelyExits(boundIf.ThenBranch);
        bool elseExits = boundIf.ElseBranch != null && DefinitelyExits(boundIf.ElseBranch);
        if (thenExits == elseExits)
        {
            return;
        }

        bool useTrueType = elseExits;
        var narrowings = DropNarrowingsWrittenIn(
            useTrueType
                ? TryGetTruePathNullCheckNarrowings(ifStmt.Condition)
                : TryGetFalsePathNullCheckNarrowings(ifStmt.Condition),
            ifStmt.Condition);
        // The branch that does not exit flows into the following statements, so
        // what it writes invalidates the guard too.
        var survivingBranch = useTrueType ? ifStmt.ThenBranch : ifStmt.ElseBranch;
        if (survivingBranch != null)
            narrowings = DropNarrowingsWrittenIn(narrowings, survivingBranch);
        if (narrowings.Count == 0)
        {
            return;
        }

        Dictionary<NarrowKey, PathNarrowing>? memberTypes = null;
        foreach (var narrowing in narrowings)
        {
            var narrowedType = useTrueType ? narrowing.TrueType : narrowing.FalseType;
            if (narrowing.Symbol != null)
            {
                if (narrowedType.Equals(narrowing.Symbol.Type))
                    continue;
                originalTypes.Add(NarrowSymbol(narrowing.Symbol, narrowedType));
                continue;
            }

            if (narrowing.AccessPath is { } key)
            {
                memberTypes ??= new Dictionary<NarrowKey, PathNarrowing>();
                memberTypes[key] = new PathNarrowing(narrowedType, _functionDepth);
            }
        }

        if (memberTypes != null)
            _memberAccessNarrowingScopes.Push(memberTypes);
    }

    private void ApplyAssertionNarrowingForFollowingStatements(
        SyntaxNode statement,
        List<SymbolNarrowSave> originalTypes)
    {
        if (statement is not ExpressionStatementSyntax { Expression: CallExpressionSyntax call } ||
            TryGetAssertionNarrowing(call) is not { } narrowing ||
            narrowing.Symbol == null ||
            narrowing.TrueType.Equals(narrowing.Symbol.Type))
        {
            return;
        }

        originalTypes.Add(NarrowSymbol(narrowing.Symbol, narrowing.TrueType));
    }

    private NullCheckNarrowing? TryGetAssertionNarrowing(CallExpressionSyntax call)
    {
        if (call.Callee is not IdentifierExpressionSyntax callee ||
            _symbolTable.Lookup(callee.Name) is not FunctionSymbol function ||
            function.AssertionParameterName == null ||
            function.AssertionTargetType == null)
        {
            return null;
        }

        var parameterIndex = function.Parameters.FindIndex(parameter => parameter.Name == function.AssertionParameterName);
        if (parameterIndex < 0 || parameterIndex >= call.Arguments.Count ||
            call.Arguments[parameterIndex] is not IdentifierExpressionSyntax identifier)
        {
            return null;
        }

        var symbol = _symbolTable.Lookup(identifier.Name);
        if (symbol is not (LocalSymbol or ParameterSymbol))
            return null;

        return new NullCheckNarrowing(
            symbol,
            null,
            symbol.Type,
            function.AssertionTargetType,
            symbol.Type);
    }

    private static bool DefinitelyExits(BoundNode statement) =>
        statement switch
        {
            BoundReturnStatement or BoundThrowStatement or BoundBreakStatement or BoundContinueStatement => true,
            BoundBlockStatement block => block.Statements.Count > 0 && DefinitelyExits(block.Statements[^1]),
            BoundIfStatement ifStmt => ifStmt.ElseBranch != null &&
                                       DefinitelyExits(ifStmt.ThenBranch) &&
                                       DefinitelyExits(ifStmt.ElseBranch),
            _ => false
        };

    // A `let` initialised with an arrow is a variable (it can be reassigned), but
    // the arrow may refer to the variable itself or to later `let` arrows. The
    // symbol is declared before any initializer is bound, with the type taken
    // from the signature, and completed once the initializer is bound.
    private readonly Dictionary<VariableDeclarationSyntax, LocalSymbol> _predeclaredLambdaVariables =
        new(ReferenceEqualityComparer.Instance);

    // RT-58: hoisted `let` arrows whose declaration has not been bound yet (the temporal dead zone), and the
    // function depths of enclosing function declarations / methods / const arrows (bodies that can run early).
    private readonly Dictionary<LocalSymbol, (List<SyntaxNode> List, int Index)?> _pendingLambdaSymbols = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<VariableDeclarationSyntax, (List<SyntaxNode> List, int Index)> _lambdaDeclPos = new(ReferenceEqualityComparer.Instance);
    // Initialisers of hoisted `let` arrows being bound (their bodies are deferred until the arrow is called).
    private readonly List<(List<SyntaxNode> List, int Index)> _lambdaInitStack = new();
    private readonly Dictionary<LocalSymbol, (List<SyntaxNode> List, int Index)> _lambdaSymbolPos = new(ReferenceEqualityComparer.Instance);
    private readonly List<int> _hoistedBodyDepths = new();

    // `let f = () => ...`, or an object/array literal that holds functions
    // (`const o = { f: n => o.f(n - 1) }`). A `const` arrow is a static function.
    private static bool NeedsPredeclaration(VariableDeclarationSyntax varDecl) =>
        varDecl.Initializer switch
        {
            LambdaExpressionSyntax => !varDecl.IsConst,
            ObjectLiteralExpressionSyntax or ArrayLiteralExpressionSyntax => ContainsLambda(varDecl.Initializer),
            _ => false
        };

    private static bool ContainsLambda(SyntaxNode node)
    {
        if (node is LambdaExpressionSyntax)
            return true;
        foreach (var child in node.GetChildren())
            if (ContainsLambda(child))
                return true;
        return false;
    }

    // `hoisting` (block/module pre-pass) only covers `let` arrows; literals holding
    // functions are declared when their own declaration is reached.
    private void PredeclareLambdaVariable(VariableDeclarationSyntax varDecl, bool hoisting = true)
    {
        if (!NeedsPredeclaration(varDecl) || hoisting && varDecl.Initializer is not LambdaExpressionSyntax)
            return;
        // RT-51: a hoisted `var` already has its symbol (EnterFunctionVarScope).
        if (varDecl.IsVar && InFunctionVarScope)
            return;

        TsType type;
        if (varDecl.TypeAnnotation != null)
            type = ResolveType(varDecl.TypeAnnotation);
        else if (varDecl.Initializer is not LambdaExpressionSyntax lambda)
            type = TsType.Any; // object/array literal holding functions: typed once bound
        else
        {
            PushTypeParameters(lambda.GenericParameters);
            var declaredReturn = lambda.ReturnType != null ? ResolveType(lambda.ReturnType) : TsType.Any;
            var returnType = lambda.IsGenerator ? TsType.Any : NormalizeFunctionReturnType(declaredReturn, lambda.IsAsync);
            type = new TsFunctionType(lambda.Parameters.Select(CreateTypeParameter).ToList(), returnType);
            PopTypeParameters();
        }

        var symbol = new LocalSymbol(varDecl.Name, type, varDecl.Range, varDecl.IsConst)
        {
            IsExported = varDecl.IsExported,
            HasKnownAssignment = true
        };
        DefineWithDepth(symbol);
        _predeclaredLambdaVariables[varDecl] = symbol;
        if (hoisting)
        {
            symbol.IsHoistedLambda = true;
            _pendingLambdaSymbols[symbol] = _lambdaDeclPos.TryGetValue(varDecl, out var declPos) ? declPos : null;
            if (declPos != default)
                _lambdaSymbolPos[symbol] = declPos;
        }
    }

    private BoundNode BindVariableDeclaration(VariableDeclarationSyntax varDecl)
    {
        if (varDecl.IsVar)
        {
            if (InFunctionVarScope)
                return BindVarDeclarator(varDecl);
            // Module level: a direct `var` is a module declaration like `let`; the header of a `for` statement keeps
            // its for-local behaviour; anything else would have to hoist into the module.
            if (_functionDepth != 0 && !(_inNestedTopLevelStatement && _functionDepth == 1 && _bindingForHeaderInitializer))
                _diagnostics.Error("'var' is not supported inside a nested statement at module top level (it would have to hoist into the module); declare it at the top level, in a function, or use 'let'", varDecl.Range.Start);
        }
        if (!_predeclaredLambdaVariables.ContainsKey(varDecl))
            PredeclareLambdaVariable(varDecl, hoisting: false);
        _predeclaredLambdaVariables.Remove(varDecl, out var predeclared);
        if (predeclared != null)
            _pendingLambdaSymbols.Remove(predeclared);

        // `const f = (a) => ...` declares a function, not a data slot. A `let`
        // can be reassigned, so it stays a data variable holding a closure.
        if (varDecl.IsConst && varDecl.Initializer is LambdaExpressionSyntax lambdaInit)
            return BindLambdaAsFunction(varDecl.Name, lambdaInit, varDecl.IsExported, hoistedDeclaration: true);

        TsType type;
        BoundNode? initializer = null;

        if (varDecl.Initializer != null)
        {
            bool deferredInit = predeclared != null && varDecl.Initializer is LambdaExpressionSyntax &&
                _lambdaDeclPos.TryGetValue(varDecl, out var initPos) && PushLambdaInit(initPos);
            try
            {
            if (varDecl.TypeAnnotation != null)
            {
                var expectedType = ResolveType(varDecl.TypeAnnotation);
                initializer = BindExpressionWithExpectedType(varDecl.Initializer, expectedType);
            }
            else
            {
                initializer = BindExpression(varDecl.Initializer);
            }
            }
            finally
            {
                if (deferredInit)
                    _lambdaInitStack.RemoveAt(_lambdaInitStack.Count - 1);
            }
            type = varDecl.TypeAnnotation == null && !varDecl.IsConst
                ? WidenLiteralType(initializer.Type)
                : initializer.Type;

            // Runtime numeric literals default to `number` in unannotated
            // declarations, preserving existing JS-style module constants and
            // mutable reassignment behavior. Annotated declarations keep their
            // requested numeric width.
            if (varDecl.TypeAnnotation == null &&
                initializer is BoundLiteralExpression { Type: TsLiteralType { BaseType: { } literalBase } } intLiteral &&
                literalBase.Equals(TsType.Int32))
            {
                type = TsType.Number;
                initializer = new BoundLiteralExpression(
                    Convert.ToDouble(intLiteral.Value ?? 0), TsType.Number);
            }
        }
        else if (varDecl.TypeAnnotation != null)
        {
            type = ResolveType(varDecl.TypeAnnotation);
        }
        else
        {
            _diagnostics.Error("Cannot infer type without initializer", varDecl.Range.Start);
            type = TsType.Void;
        }

        if (varDecl.TypeAnnotation != null && initializer != null)
        {
            var declaredType = ResolveType(varDecl.TypeAnnotation);
            if (!TsType.IsCompatibleWith(initializer.Type, declaredType) && !IsToInt32Normalized(initializer, declaredType))
            {
                _diagnostics.Error($"Type mismatch: cannot assign {initializer.Type} to {declaredType}{IntegerHint(initializer, declaredType)}",
                    varDecl.Range.Start);
            }
            type = declaredType;
        }

        var symbol = predeclared ?? new LocalSymbol(varDecl.Name, type, varDecl.Range, varDecl.IsConst)
        {
            IsExported = varDecl.IsExported,
            DeclaredWithoutInitializer = initializer == null,
            HasKnownAssignment = initializer != null,
            IsInferredNativeBigIntRoot = varDecl.IsConst && varDecl.TypeAnnotation == null &&
                IsNativeBigIntRoot(initializer),
            IsInferredNativeStringRawRoot = varDecl.IsConst && varDecl.TypeAnnotation == null &&
                IsProvenNativeStringRawRoot(initializer)
        };
        if (_instanceofOwner is { HasSites: true } owner && _functionDepth == 1 &&
            varDecl.IsConst && varDecl.TypeAnnotation == null && varDecl.Initializer is NewExpressionSyntax &&
            initializer is BoundNewExpression pending && pending.MathDeclaredAllocation != null)
            _instanceofConstOrigins.Add(symbol, new(owner, symbol, varDecl, pending));

        // AG: si la variable contiene el valor-clase de una expresión de clase
        // (`let C = class {...}`) o de una clase declarada (`let K = C`), los
        // accesos a miembro sobre ella son estáticos (AG-D5). El tercer brazo
        // propaga el valor-clase en alias de alias (`let K2 = K`).
        if (varDecl.IsConst && !varDecl.IsExported && varDecl.TypeAnnotation == null &&
            _objectAliasesWithNamedExports?.Contains(varDecl) != true &&
            varDecl.Initializer is IdentifierExpressionSyntax &&
            initializer is BoundVariableExpression alias && IsProvenObjectNamespace(alias.Symbol))
        {
            _objectNamespaceAliases.Add(symbol);
            symbol.ClassValue = _builtinObjectNamespace; // IR representation, not proof.
        }
        else if (initializer is BoundClassExpression classExpr)
            symbol.ClassValue = classExpr.Declaration.Symbol;
        else if (initializer is BoundVariableExpression { Symbol: ClassSymbol classSym } &&
            !ReferenceEquals(classSym, _builtinObjectNamespace))
            symbol.ClassValue = classSym;
        else if (initializer is BoundVariableExpression { Symbol: LocalSymbol { ClassValue: { } classValue } } &&
            !ReferenceEquals(classValue, _builtinObjectNamespace))
            symbol.ClassValue = classValue;
        if (varDecl.IsConst && initializer != null && IsBuiltinUint8ArrayConstructor(initializer))
            _uint8ConstructorAliases.Add(symbol);
        if (_functionDepth > 0 && !varDecl.IsExported && varDecl.TypeAnnotation == null &&
            varDecl.Initializer is NewExpressionSyntax && initializer is BoundNewExpression { IsNativeTextEncoder: true })
            _nativeEncoderLocals.Add(symbol);

        if (symbol.IsConst && initializer != null &&
            (IsCompileTimeConstant(initializer) || IsModuleConstantExpression(initializer)))
            symbol.ConstantInitializer = initializer;
        if (predeclared != null)
            symbol.Type = type;
        else
            DefineWithDepth(symbol);
        if (symbol.IsExported)
            _exports[varDecl.ExportName ?? symbol.Name] = symbol;

        if (initializer != null && symbol.Type == TsType.BigInt && varDecl.TypeAnnotation != null) initializer = CoerceForBigInt(initializer, TsType.BigInt);
        var bound = new BoundVariableDeclaration(symbol, initializer)
        {
            IsLet = varDecl.IsLet
        };
        if (varDecl.Initializer is NewExpressionSyntax && initializer is BoundNewExpression direct &&
            direct.ConstructedType is TsClassType && ReferenceEquals(type, direct.ConstructedType))
            _taggedLocals.TryAdd(symbol, bound);
        return bound;
    }

    private void ReportNeverInitializedLocalReads()
    {
        var reported = new HashSet<LocalSymbol>();
        foreach (var (symbol, location) in _readsOfNeverInitializedLocals)
        {
            if (!symbol.DeclaredWithoutInitializer || symbol.HasKnownAssignment || !reported.Add(symbol))
                continue;
            _diagnostics.Error($"Variable '{symbol.Name}' is used before being assigned", location);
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
            BoundArrayLiteralExpression array => array.Elements.All(IsCompileTimeConstant),
            BoundObjectLiteralExpression obj => obj.Properties.All(property => IsCompileTimeConstant(property.Value)),
            BoundVariableExpression { Symbol: LocalSymbol { ConstantInitializer: BoundNode } } => true,
            _ => false
        };
    }

    private static bool IsModuleConstantExpression(BoundNode node)
    {
        return node switch
        {
            BoundLambdaExpression => true,
            BoundCastExpression cast => IsModuleConstantExpression(cast.Operand) || IsCompileTimeConstant(cast.Operand),
            BoundArrayLiteralExpression array => array.Elements.All(e => IsCompileTimeConstant(e) || IsModuleConstantExpression(e)),
            BoundObjectLiteralExpression obj => obj.Properties.All(property =>
                IsCompileTimeConstant(property.Value) || IsModuleConstantExpression(property.Value)),
            BoundMemberAccessExpression member =>
                IsCompileTimeConstant(member.Object) || IsModuleConstantExpression(member.Object),
            BoundVariableExpression { Symbol: LocalSymbol { ConstantInitializer: BoundNode } } => true,
            _ => false
        };
    }

    private BoundNode? BindBodyWithInt64ReturnProvenance(SyntaxNode body, TypeSyntax? annotation, TsType declaredType)
    {
        // Use the resolved annotated declaration type, not the possibly
        // unwrapped body expectation of an async function or a contextual type.
        bool previous = _currentFunctionHasExplicitInt64Return;
        _currentFunctionHasExplicitInt64Return = annotation != null && declaredType == TsType.Int64;
        // RT-51: `var` declarators of this function are declared once, up front.
        var varScope = EnterFunctionVarScope(body);
        BoundNode? bound = null;
        try { bound = BindNode(body); }
        finally { bound = ExitFunctionVarScope(varScope, bound); _currentFunctionHasExplicitInt64Return = previous; }
        return bound;
    }

    // GC-04 D4: a value of static type any/int32/int64 entering a bigint slot becomes a BigInt at runtime.
    private static BoundNode CoerceForBigInt(BoundNode? value, TsType target)
    {
        if (value is null || target != TsType.BigInt) return value!;
        return value.Type is TsAnyType || value.Type == TsType.Int32 || value.Type == TsType.Int64
            ? new BoundCastExpression(value, target) { CoercesToBigInt = true }
            : value;
    }

    private BoundReturnStatement BindReturn(ReturnStatementSyntax ret)
    {
        if (_functionDepth == 0 || _inNestedTopLevelStatement && _functionDepth == 1)
            _diagnostics.Error("'return' is not allowed at module top level", ret.Range.Start);
        if (_constructorSupers is { Calls: 0 } supers && supers.Depth == _functionDepth &&
            ReferenceEquals(_currentReceiver, supers.Receiver))
            supers.EarlyReturn ??= ret.Range.Start;
        var expectedReturnType = _currentFunctionReturnType is { } functionReturnType && functionReturnType != TsType.Void
            ? functionReturnType
            : null;
        BoundNode? value = ret.Value != null
            ? expectedReturnType != null
                ? BindExpressionWithExpectedType(ret.Value, expectedReturnType)
                : BindExpression(ret.Value)
            : null;

        if (_currentFunctionReturnType != null && _currentFunctionReturnType != TsType.Void)
        {
            if (value == null)
            {
                _diagnostics.Error(
                    $"Function returns '{_currentFunctionReturnType}' but return statement has no value",
                    ret.Range.Start, DiagnosticCode.TS2009);
            }
            else if (!IsReturnCompatible(value.Type, _currentFunctionReturnType) && !IsToInt32Normalized(value, _currentFunctionReturnType))
            {
                _diagnostics.Error(
                    $"Cannot return '{value.Type}' from function returning '{_currentFunctionReturnType}'{IntegerHint(value, _currentFunctionReturnType)}",
                    ret.Range.Start, DiagnosticCode.TS2010);
            }
        }
        else if (_currentFunctionReturnType == TsType.Void && value != null)
        {
            _diagnostics.Warning(
                "Function returns 'void' but return statement has a value",
                ret.Range.Start, DiagnosticCode.TS2011);
        }

        if (value != null && expectedReturnType == TsType.BigInt) value = CoerceForBigInt(value, TsType.BigInt);
        return new BoundReturnStatement(value)
        {
            HasExplicitInt64Return = _currentFunctionHasExplicitInt64Return && expectedReturnType == TsType.Int64
        };
    }

    private BoundYieldStatement BindYield(YieldStatementSyntax yield)
    {
        if (!_currentFunctionIsGenerator)
            _diagnostics.Error("'yield' can only be used inside a generator function", yield.Range.Start);

        // RT-82: a fresh literal operand takes the declared element type of the generator as its expected type.
        // The operand is not otherwise checked against it, exactly as before.
        BoundNode? value = null;
        if (yield.Value != null)
            value = IsUnspreadFreshLiteral(yield.Value) && DeclaredYieldType() is { } yieldType &&
                    !ContainsEnumOrSizedNumeric(yieldType)
                ? BindExpressionWithExpectedType(yield.Value, yieldType)
                : BindExpression(yield.Value);
        return new BoundYieldStatement(value);
    }

    // `Generator<T, ...>`, `Iterable<T>`, `IterableIterator<T>`, `Iterator<T>` resolve to opaque types without the
    // argument, so the element type is read from the annotation. A user-declared type of the same name is not one.
    private TsType? DeclaredYieldType()
    {
        if (_currentYieldAnnotation is not NamedTypeSyntax { Name: "Generator" or "Iterable" or "IterableIterator" or "Iterator" or "AsyncGenerator" or "AsyncIterable" or "AsyncIterableIterator" or "AsyncIterator" } named ||
            named.TypeArguments.Count == 0)
            return null;
        if (ResolveType(named) is not TsClassType { Name: var resolvedName } || resolvedName != named.Name ||
            _classTypes.ContainsKey(named.Name))
            return null;
        return ResolveType(named.TypeArguments[0]);
    }

    private static TsType NormalizeFunctionReturnType(TsType declaredReturnType, bool isAsync)
    {
        if (!isAsync)
            return declaredReturnType;
        // Promise<Awaited<C>>: an async function declared `R | Promise<R>` yields Promise<R>.
        var awaited = TsType.AwaitedType(declaredReturnType);
        return declaredReturnType is TsPromiseType declaredPromise && ReferenceEquals(awaited, declaredPromise.ElementType)
            ? declaredReturnType
            : new TsPromiseType(awaited);
    }

    private static TsType BodyReturnType(TsType functionReturnType, bool isAsync)
    {
        return isAsync && functionReturnType is TsPromiseType promise
            ? promise.ElementType
            : functionReturnType;
    }

    private bool IsReturnCompatible(TsType actualType, TsType expectedType)
    {
        if (TsType.IsCompatibleWith(actualType, expectedType))
            return true;
        return _currentFunctionIsAsync &&
               actualType is TsPromiseType actualPromise &&
               TsType.IsCompatibleWith(actualPromise.ElementType, expectedType);
    }

    private BoundIfStatement BindIf(IfStatementSyntax ifStmt)
    {
        var condition = BindExpression(ifStmt.Condition);
        ValidateCondition(condition, ifStmt.Condition.Range.Start);
        var trueNarrowings = DropNarrowingsWrittenIn(TryGetTruePathNullCheckNarrowings(ifStmt.Condition), ifStmt.Condition);
        var thenBranch = trueNarrowings.Count > 0
            ? BindStatementWithTemporaryNarrowings(ifStmt.ThenBranch, trueNarrowings, useTrueType: true)
            : BindStatement(ifStmt.ThenBranch);
        var falseNarrowings = ifStmt.ElseBranch != null
            ? DropNarrowingsWrittenIn(TryGetFalsePathNullCheckNarrowings(ifStmt.Condition), ifStmt.Condition)
            : new List<NullCheckNarrowing>();
        var elseBranch = ifStmt.ElseBranch != null
            ? falseNarrowings.Count > 0
                ? BindStatementWithTemporaryNarrowings(ifStmt.ElseBranch, falseNarrowings, useTrueType: false)
                : BindStatement(ifStmt.ElseBranch)
            : null;
        return new BoundIfStatement(condition, thenBranch, elseBranch);
    }

    // RT-65: an array pattern over a statically typed Set, Map or string reads its elements in iteration order
    // (the IterableValues snapshot, then the usual index reads); every other source keeps the plain index reads.
    private static bool ReadsThroughIteration(TsType? type)
    {
        if (type is TsLiteralType literal)
            type = literal.BaseType;
        return type is TsSetType or TsMapType || (type != null && type.Equals(TsType.String));
    }

    private static TsType? StaticElementType(TsType? sourceType, int index)
    {
        if (sourceType is TsLiteralType literal)
            sourceType = literal.BaseType;
        return sourceType switch
        {
            TsArrayType array => array.ElementType,
            TsTupleType tuple when index < tuple.ElementTypes.Count => tuple.ElementTypes[index],
            TsSetType set => set.ElementType,
            TsMapType map => new TsTupleType([map.KeyType, map.ValueType]),
            _ when ReadsThroughIteration(sourceType) => TsType.String,
            _ => null
        };
    }

    private BoundNode BindDestructuringVariableDeclaration(DestructuringVariableDeclarationSyntax declaration)
    {
        if (declaration.Initializer == null)
            return new BoundBlockStatement(new List<BoundNode>());

        var source = BindExpression(declaration.Initializer);
        var sourceType = source.Type;
        if (declaration.Pattern is ArrayLiteralExpressionSyntax && ReadsThroughIteration(sourceType))
            source = new BoundIterableValuesExpression(source);
        var temp = new LocalSymbol($"$destructure_{_forOfCounter++}", source.Type, declaration.Range, isConst: true);
        DefineWithDepth(temp);
        var statements = new List<BoundNode> { new BoundVariableDeclaration(temp, source) };

        if (declaration.Pattern != null)
        {
            BindDestructuringDeclarationPattern(
                declaration.Pattern,
                new BoundVariableExpression(temp),
                declaration.IsConst,
                statements,
                useScopedKeys: IsFlatComputedRestPattern(declaration.Pattern),
                sourceType: sourceType);
            MarkLetDeclarations(statements, declaration.IsLet);
            return new BoundBlockStatement(statements);
        }

        for (int i = 0; i < declaration.Elements.Count; i++)
        {
            var element = declaration.Elements[i];
            if (string.IsNullOrEmpty(element.Name))
                continue;
            if (element.IsRest)
            {
                if (!declaration.IsArray)
                {
                    var excluded = declaration.Elements.Take(i).Where(e => !string.IsNullOrEmpty(e.Name)).Select(e => e.SourceName).ToList();
                    var objectRestSymbol = new LocalSymbol(element.Name, TsType.Any, element.Range, declaration.IsConst);
                    DefineWithDepth(objectRestSymbol);
                    statements.Add(new BoundVariableDeclaration(objectRestSymbol,
                        new BoundObjectRestExpression(new BoundVariableExpression(temp), excluded)));
                    continue;
                }
                var restSymbol = new LocalSymbol(element.Name, new TsArrayType(TsType.Any), element.Range, declaration.IsConst);
                DefineWithDepth(restSymbol);
                statements.Add(new BoundVariableDeclaration(restSymbol,
                    new BoundArraySliceExpression(new BoundVariableExpression(temp), i)));
                continue;
            }

            BoundNode value = declaration.IsArray
                ? new BoundIndexExpression(new BoundVariableExpression(temp), new BoundLiteralExpression(i, TsType.Int32), TsType.Any)
                : new BoundMemberAccessExpression(new BoundVariableExpression(temp), new PropertySymbol(element.SourceName, TsType.Any, element.Range));
            if (element.DefaultValue != null)
            {
                var fallback = BindExpression(element.DefaultValue);
                var isUndefined = new BoundBinaryExpression(value, TokenKind.TripleEquals,
                    new BoundLiteralExpression(null, TsType.Void), TsType.Bool);
                value = new BoundConditionalExpression(isUndefined, fallback, value, TsType.Any);
            }

            var symbol = new LocalSymbol(element.Name, TsType.Any, element.Range, declaration.IsConst);
            DefineWithDepth(symbol);
            statements.Add(new BoundVariableDeclaration(symbol, value));
        }
        MarkLetDeclarations(statements, declaration.IsLet);
        return new BoundBlockStatement(statements);
    }

    // Per-iteration bindings (RT-48) only apply to `let`; `var` keeps one shared binding.
    private static void MarkLetDeclarations(List<BoundNode> statements, bool isLet)
    {
        if (!isLet)
            return;
        foreach (var statement in statements)
            if (statement is BoundVariableDeclaration declaration)
                declaration.IsLet = true;
    }

    private void BindDestructuringDeclarationPattern(
        ExpressionSyntax pattern,
        BoundNode source,
        bool isConst,
        List<BoundNode> statements,
        bool useScopedKeys = false,
        TsType? sourceType = null)
    {
        switch (pattern)
        {
            case ArrayLiteralExpressionSyntax array:
                for (int i = 0; i < array.Elements.Count; i++)
                {
                    var element = array.Elements[i];
                    if (element is SpreadExpressionSyntax spread)
                    {
                        DeclareDestructuringBinding(spread.Expression, new BoundArraySliceExpression(source, i), isConst, statements);
                        continue;
                    }
                    if (element is OmittedExpressionSyntax) continue;

                    var value = new BoundIndexExpression(source, new BoundLiteralExpression(i, TsType.Int32), TsType.Any);
                    BindDestructuringDeclarationElement(element, value, isConst, statements, StaticElementType(sourceType, i));
                }
                break;

            case ObjectLiteralExpressionSyntax obj:
                var excluded = new List<string>();
                List<BoundNode>? scoped = useScopedKeys ? [] : null;
                foreach (var property in obj.Properties)
                {
                    if (property is ObjectSpreadPropertySyntax spread)
                    {
                        var rest = scoped is null
                            ? new BoundObjectRestExpression(source, excluded.ToList())
                            : BoundObjectRestExpression.WithScopedExclusions(source, excluded.ToList(), scoped.ToList());
                        DeclareDestructuringBinding(spread.Value, rest, isConst, statements);
                        continue;
                    }

                    if (property is ComputedObjectPropertySyntax computed)
                    {
                        var key = BindExpression(computed.KeyExpression);
                        BoundNode value = scoped is null
                            ? new BoundIndexExpression(source, key, TsType.Any)
                            : CaptureObjectRestKey(source, key, computed.Range, scoped, statements);
                        BindDestructuringDeclarationElement(computed.Value, value, isConst, statements);
                    }
                    else
                    {
                        excluded.Add(property.Key);
                        scoped?.Add(new BoundLiteralExpression(property.Key, TsType.String));
                        var value = new BoundMemberAccessExpression(source, new PropertySymbol(property.Key, TsType.Any, property.Range));
                        BindDestructuringDeclarationElement(property.Value, value, isConst, statements);
                    }
                }
                break;

            default:
                DeclareDestructuringBinding(pattern, source, isConst, statements);
                break;
        }
    }

    private void BindDestructuringDeclarationElement(
        ExpressionSyntax targetPattern,
        BoundNode value,
        bool isConst,
        List<BoundNode> statements,
        TsType? staticType = null)
    {
        ExpressionSyntax target = targetPattern;
        ExpressionSyntax? defaultValue = null;
        if (targetPattern is AssignmentExpressionSyntax { OperatorToken.Kind: TokenKind.Equals } defaulted)
        {
            target = defaulted.Target;
            defaultValue = defaulted.Value;
        }

        value = ApplyDestructuringDefault(value, defaultValue);
        if (target is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax)
        {
            var nestedTemp = new LocalSymbol($"$destructure_nested_{_forOfCounter++}", TsType.Any, target.Range, isConst: true);
            DefineWithDepth(nestedTemp);
            if (target is ArrayLiteralExpressionSyntax && ReadsThroughIteration(staticType))
                value = new BoundIterableValuesExpression(value);
            statements.Add(new BoundVariableDeclaration(nestedTemp, value));
            BindDestructuringDeclarationPattern(target, new BoundVariableExpression(nestedTemp), isConst, statements,
                sourceType: target is ArrayLiteralExpressionSyntax ? staticType : null);
            return;
        }

        DeclareDestructuringBinding(target, value, isConst, statements);
    }

    private void DeclareDestructuringBinding(ExpressionSyntax target, BoundNode value, bool isConst, List<BoundNode> statements)
    {
        if (target is not IdentifierExpressionSyntax identifier)
        {
            _diagnostics.Error("Invalid destructuring binding target", target.Range.Start);
            return;
        }

        var symbol = new LocalSymbol(identifier.Name, TsType.Any, target.Range, isConst);
        DefineWithDepth(symbol);
        statements.Add(new BoundVariableDeclaration(symbol, value));
    }

    private BoundSwitchStatement BindSwitch(SwitchStatementSyntax switchStmt)
    {
        // A switch introduces one lexical scope shared by every clause.  This
        // matters for `let`/`const` declarations and for closures created in a
        // clause; creating a scope per case would not match JavaScript.
        var expression = BindExpression(switchStmt.Expression);
        _symbolTable.PushScope();
        using var promiseMask = new PromiseValueMask(this,
            switchStmt.Clauses.SelectMany(c => c.Statements).Any(OwnsPromiseValue));
        if (_errorHeritageRelevant)
            _errorPendingLexical.Push(switchStmt.Clauses.SelectMany(c => c.Statements)
                .SelectMany(ErrorDeclaredBindings).ToHashSet(StringComparer.Ordinal));
        _breakableDepth++;
        try
        {
            // Function declarations are hoisted across the switch body just as
            // they are across a normal block.
            var switchFunctions = switchStmt.Clauses
                .SelectMany(clause => clause.Statements)
                .OfType<FunctionDeclarationSyntax>()
                .ToList();
            CheckOverloadImplementations(switchFunctions);
            foreach (var declaration in switchFunctions)
                DeclareFunctionSignature(declaration);

            var clauses = new List<BoundSwitchClause>();
            var hasDefault = false;
            foreach (var clause in switchStmt.Clauses)
            {
                var test = clause.Test != null ? BindExpression(clause.Test) : null;
                hasDefault |= clause.Test == null;
                var statements = clause.Statements.Select(BindStatement).ToList();
                clauses.Add(new BoundSwitchClause(test, statements));
            }

            ValidateSwitchExhaustiveness(switchStmt, expression.Type, hasDefault);
            return new BoundSwitchStatement(expression, clauses);
        }
        finally
        {
            _breakableDepth--;
            if (_errorHeritageRelevant)
                _errorPendingLexical.Pop();
            _symbolTable.PopScope();
        }
    }

    private void ValidateSwitchExhaustiveness(SwitchStatementSyntax switchStmt, TsType switchedType, bool hasDefault)
    {
        if (hasDefault)
            return;

        var expectedCases = GetSwitchExhaustiveCases(switchStmt.Expression, switchedType);
        if (expectedCases.Count == 0)
            return;

        var seenCases = new HashSet<TsType>();
        foreach (var clause in switchStmt.Clauses)
        {
            if (clause.Test == null)
                continue;

            if (TryGetExpressionLiteralType(clause.Test, out var literal))
                seenCases.Add(literal);
            else if (clause.Test is IdentifierExpressionSyntax { Name: "undefined" })
                seenCases.Add(TsType.Undefined);
            else if (clause.Test is LiteralExpressionSyntax { Token.Kind: TokenKind.NullLiteral })
                seenCases.Add(TsType.Null);
        }

        var missing = expectedCases
            .Where(expected => seenCases.All(seen => !seen.Equals(expected)))
            .ToList();
        if (missing.Count == 0)
            return;

        _diagnostics.Error(
            $"Switch is not exhaustive; missing case(s): {string.Join(", ", missing.Select(type => type.Name))}",
            switchStmt.Range.Start,
            DiagnosticCode.TS2016);
    }

    private List<TsType> GetSwitchExhaustiveCases(ExpressionSyntax expression, TsType switchedType)
    {
        if (switchedType is TsUnionType literalUnion && literalUnion.Types.All(IsSwitchLiteralCaseType))
            return DistinctTypes(literalUnion.Types);

        if (expression is not MemberAccessExpressionSyntax { Object: IdentifierExpressionSyntax receiver } memberAccess ||
            _symbolTable.Lookup(receiver.Name) is not { } symbol ||
            symbol is not (LocalSymbol or ParameterSymbol))
        {
            return new List<TsType>();
        }

        var candidates = symbol.Type is TsUnionType union
            ? union.Types
            : new List<TsType> { symbol.Type };

        var cases = new List<TsType>();
        foreach (var candidate in candidates)
        {
            if (!TryGetReadableMemberType(candidate, memberAccess.MemberName, out var memberType))
                return new List<TsType>();

            if (memberType is TsUnionType memberUnion)
            {
                if (!memberUnion.Types.All(IsSwitchLiteralCaseType))
                    return new List<TsType>();
                cases.AddRange(memberUnion.Types);
            }
            else if (IsSwitchLiteralCaseType(memberType))
            {
                cases.Add(memberType);
            }
            else
            {
                return new List<TsType>();
            }
        }

        return DistinctTypes(cases);
    }

    private static bool IsSwitchLiteralCaseType(TsType type) =>
        type is TsLiteralType or TsNullType or TsUndefinedType;

    private BoundNode BindStatementWithTemporaryType(SyntaxNode statement, Symbol symbol, TsType type)
    {
        var previous = NarrowSymbol(symbol, type);
        try
        {
            return BindStatement(statement);
        }
        finally
        {
            RestoreSymbol(previous);
        }
    }

    private BoundNode BindStatementWithTemporaryTypes(
        SyntaxNode statement,
        IReadOnlyList<(Symbol Symbol, TsType Type)> types)
    {
        var previous = new List<SymbolNarrowSave>();
        foreach (var item in types)
            previous.Add(NarrowSymbol(item.Symbol, item.Type));

        try
        {
            return BindStatement(statement);
        }
        finally
        {
            for (int i = previous.Count - 1; i >= 0; i--)
                RestoreSymbol(previous[i]);
        }
    }

    private BoundNode BindStatementWithTemporaryNarrowings(
        SyntaxNode statement,
        IReadOnlyList<NullCheckNarrowing> narrowings,
        bool useTrueType)
    {
        return BindWithTemporaryNarrowings(narrowings, useTrueType, () => BindStatement(statement));
    }

    private T BindWithTemporaryNarrowings<T>(
        IReadOnlyList<NullCheckNarrowing> narrowings,
        bool useTrueType,
        Func<T> bind)
    {
        var previousSymbols = new List<SymbolNarrowSave>();
        Dictionary<NarrowKey, PathNarrowing>? memberTypes = null;

        foreach (var narrowing in narrowings)
        {
            var narrowedType = useTrueType ? narrowing.TrueType : narrowing.FalseType;
            if (narrowing.Symbol != null)
            {
                previousSymbols.Add(NarrowSymbol(narrowing.Symbol, narrowedType));
                continue;
            }

            if (narrowing.AccessPath is { } key)
            {
                memberTypes ??= new Dictionary<NarrowKey, PathNarrowing>();
                memberTypes[key] = new PathNarrowing(narrowedType, _functionDepth);
            }
        }

        if (memberTypes != null)
        {
            _memberAccessNarrowingScopes.Push(memberTypes);
        }

        try
        {
            return bind();
        }
        finally
        {
            if (memberTypes != null)
            {
                _memberAccessNarrowingScopes.Pop();
            }

            for (int i = previousSymbols.Count - 1; i >= 0; i--)
                RestoreSymbol(previousSymbols[i]);
        }
    }

    private NullCheckNarrowing? TryGetNullCheckNarrowing(ExpressionSyntax condition)
    {
        if (condition is UnaryExpressionSyntax { IsPrefix: true, OperatorToken.Kind: TokenKind.Bang } negation)
        {
            var inner = TryGetConditionNarrowing(negation.Operand);
            return inner == null ? null : inner with { TrueType = inner.FalseType, FalseType = inner.TrueType };
        }

        // Truthiness: `if (x)` / `if (this.p)`. Only null and undefined leave the
        // true branch; the false branch keeps the original type because 0, "" and
        // false are falsy too.
        if (condition is IdentifierExpressionSyntax truthyIdentifier)
        {
            var truthySymbol = _symbolTable.Lookup(truthyIdentifier.Name);
            if (truthySymbol is not (LocalSymbol or ParameterSymbol) ||
                !TryRemoveNullish(truthySymbol.Type, out var truthyNonNull))
                return null;
            return new NullCheckNarrowing(truthySymbol, null, truthySymbol.Type, truthyNonNull, truthySymbol.Type);
        }

        if (condition is MemberAccessExpressionSyntax truthyMember &&
            GetMemberAccessPath(truthyMember) is { } truthyKey)
        {
            var truthyType = BindSilently(() => BindExpression(truthyMember).Type);
            if (!TryRemoveNullish(truthyType, out var truthyMemberNonNull))
                return null;
            return new NullCheckNarrowing(null, truthyKey, truthyType, truthyMemberNonNull, truthyType);
        }

        if (condition is not BinaryExpressionSyntax binary)
        {
            return null;
        }

        if (binary.OperatorToken.Kind == TokenKind.AmpersandAmpersand)
        {
            var left = TryGetConditionNarrowing(binary.Left);
            if (left != null && !left.TrueType.Equals(left.OriginalType))
            {
                return new NullCheckNarrowing(left.Symbol, left.AccessPath, left.OriginalType, left.TrueType, left.OriginalType);
            }

            var right = TryGetConditionNarrowing(binary.Right);
            if (right != null && !right.TrueType.Equals(right.OriginalType))
            {
                return new NullCheckNarrowing(right.Symbol, right.AccessPath, right.OriginalType, right.TrueType, right.OriginalType);
            }

            return null;
        }

        if (binary.OperatorToken.Kind == TokenKind.PipePipe)
        {
            var left = TryGetConditionNarrowing(binary.Left);
            if (left != null && !left.FalseType.Equals(left.OriginalType))
            {
                return new NullCheckNarrowing(left.Symbol, left.AccessPath, left.OriginalType, left.OriginalType, left.FalseType);
            }

            var right = TryGetConditionNarrowing(binary.Right);
            if (right != null && !right.FalseType.Equals(right.OriginalType))
            {
                return new NullCheckNarrowing(right.Symbol, right.AccessPath, right.OriginalType, right.OriginalType, right.FalseType);
            }

            return null;
        }

        if (!TryGetIdentifierNullComparison(binary, out var identifierName, out var equalityIsTrueWhenNull))
        {
            return TryGetMemberAccessNullCheckNarrowing(binary);
        }

        var symbol = _symbolTable.Lookup(identifierName);
        if (symbol is not (LocalSymbol or ParameterSymbol))
        {
            return null;
        }

        var identifierKinds = ComparisonNullishKinds(binary);
        if (!TryRemoveNullish(symbol.Type, out var nonNullType, identifierKinds))
        {
            return null;
        }

        var identifierNullish = NullishPart(symbol.Type, identifierKinds);
        return equalityIsTrueWhenNull
            ? new NullCheckNarrowing(symbol, null, symbol.Type, identifierNullish, nonNullType)
            : new NullCheckNarrowing(symbol, null, symbol.Type, nonNullType, identifierNullish);
    }

    private NullCheckNarrowing? TryGetMemberAccessNullCheckNarrowing(BinaryExpressionSyntax binary)
    {
        if (!TryGetMemberAccessNullComparison(binary, out var accessExpression, out var equalityIsTrueWhenNull))
        {
            return null;
        }

        var accessPath = GetMemberAccessPath(accessExpression);
        if (accessPath == null || accessPath.Value.Path.Length == 0)
        {
            return null;
        }

        var accessType = BindSilently(() => BindExpression(accessExpression).Type);
        var kinds = ComparisonNullishKinds(binary);
        if (!TryRemoveNullish(accessType, out var nonNullType, kinds))
        {
            return null;
        }

        var nullishType = NullishPart(accessType, kinds);
        return equalityIsTrueWhenNull
            ? new NullCheckNarrowing(null, accessPath, accessType, nullishType, nonNullType)
            : new NullCheckNarrowing(null, accessPath, accessType, nonNullType, nullishType);
    }

    private List<NullCheckNarrowing> TryGetFalsePathNullCheckNarrowings(ExpressionSyntax condition)
    {
        if (condition is not BinaryExpressionSyntax binary)
        {
            var single = TryGetConditionNarrowing(condition);
            return single == null
                ? new List<NullCheckNarrowing>()
                : DropNarrowingsWrittenIn(new List<NullCheckNarrowing> { single }, condition);
        }

        if (binary.OperatorToken.Kind == TokenKind.PipePipe)
        {
            var result = TryGetFalsePathNullCheckNarrowings(binary.Left);
            var right = result.Count == 0
                ? TryGetFalsePathNullCheckNarrowings(binary.Right)
                : BindWithTemporaryNarrowings(result, useTrueType: false,
                    () => TryGetFalsePathNullCheckNarrowings(binary.Right));
            // A later operand that writes a guarded variable ends that guard; the right operand's own guards stay.
            result = DropNarrowingsWrittenIn(result, binary.Right);
            result.AddRange(right);
            return result;
        }

        var narrowing = TryGetConditionNarrowing(condition);
        return narrowing == null
            ? new List<NullCheckNarrowing>()
            : DropNarrowingsWrittenIn(new List<NullCheckNarrowing> { narrowing }, condition);
    }

    private List<NullCheckNarrowing> TryGetTruePathNullCheckNarrowings(ExpressionSyntax condition)
    {
        if (condition is not BinaryExpressionSyntax binary)
        {
            var single = TryGetConditionNarrowing(condition);
            return single == null
                ? new List<NullCheckNarrowing>()
                : DropNarrowingsWrittenIn(new List<NullCheckNarrowing> { single }, condition);
        }

        if (binary.OperatorToken.Kind == TokenKind.AmpersandAmpersand)
        {
            var result = TryGetTruePathNullCheckNarrowings(binary.Left);
            var right = result.Count == 0
                ? TryGetTruePathNullCheckNarrowings(binary.Right)
                : BindWithTemporaryNarrowings(result, useTrueType: true,
                    () => TryGetTruePathNullCheckNarrowings(binary.Right));
            // A later operand that writes a guarded variable ends that guard; the right operand's own guards stay.
            result = DropNarrowingsWrittenIn(result, binary.Right);
            result.AddRange(right);
            return result;
        }

        var narrowing = TryGetConditionNarrowing(condition);
        return narrowing == null
            ? new List<NullCheckNarrowing>()
            : DropNarrowingsWrittenIn(new List<NullCheckNarrowing> { narrowing }, condition);
    }

    private NullCheckNarrowing? TryGetConditionNarrowing(ExpressionSyntax condition)
    {
        return TryGetTypePredicateNarrowing(condition) ??
               TryGetTypeofNarrowing(condition) ??
               TryGetIsArrayNarrowing(condition) ??
               TryGetInstanceofNarrowing(condition) ??
               TryGetInOperatorNarrowing(condition) ??
               TryGetDiscriminatedUnionNarrowing(condition) ??
               TryGetNullCheckNarrowing(condition);
    }

    private NullCheckNarrowing? TryGetInOperatorNarrowing(ExpressionSyntax condition)
    {
        if (condition is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.InKeyword } binary ||
            !TryGetPropertyNameLiteral(binary.Left, out var propertyName) ||
            binary.Right is not IdentifierExpressionSyntax receiver ||
            _symbolTable.Lookup(receiver.Name) is not { } symbol ||
            symbol is not (LocalSymbol or ParameterSymbol))
        {
            return null;
        }

        var sourceType = symbol.Type;
        var candidates = sourceType is TsUnionType union
            ? union.Types
            : new List<TsType> { sourceType };

        var matching = candidates
            .Where(candidate => TryGetReadableMemberType(candidate, propertyName, out _))
            .ToList();
        if (matching.Count == 0 || matching.Count == candidates.Count)
            return null;

        var nonMatching = candidates
            .Where(candidate => !matching.Contains(candidate))
            .ToList();

        return new NullCheckNarrowing(
            symbol,
            null,
            sourceType,
            NormalizeUnion(matching),
            NormalizeUnion(nonMatching));
    }

    private NullCheckNarrowing? TryGetDiscriminatedUnionNarrowing(ExpressionSyntax condition)
    {
        if (condition is not BinaryExpressionSyntax binary)
            return null;

        var comparesEqual = binary.OperatorToken.Kind is TokenKind.DoubleEquals or TokenKind.TripleEquals;
        var comparesNotEqual = binary.OperatorToken.Kind is TokenKind.NotEquals or TokenKind.StrictNotEquals;
        if (!comparesEqual && !comparesNotEqual)
            return null;

        MemberAccessExpressionSyntax? memberAccess = null;
        TsLiteralType? literalType = null;
        if (binary.Left is MemberAccessExpressionSyntax leftAccess &&
            TryGetExpressionLiteralType(binary.Right, out var rightLiteral))
        {
            memberAccess = leftAccess;
            literalType = rightLiteral;
        }
        else if (binary.Right is MemberAccessExpressionSyntax rightAccess &&
                 TryGetExpressionLiteralType(binary.Left, out var leftLiteral))
        {
            memberAccess = rightAccess;
            literalType = leftLiteral;
        }

        if (memberAccess?.Object is not IdentifierExpressionSyntax receiver ||
            literalType == null ||
            _symbolTable.Lookup(receiver.Name) is not { } symbol ||
            symbol is not (LocalSymbol or ParameterSymbol) ||
            symbol.Type is not { } sourceType)
        {
            return null;
        }

        List<TsType> candidates;
        if (sourceType is TsUnionType union)
        {
            candidates = union.Types;
        }
        else if (sourceType is TsClassType or TsInterfaceType or TsGenericType)
        {
            candidates = new List<TsType> { sourceType };
        }
        else
        {
            return null;
        }

        var discriminableCandidates = candidates
            .Where(candidate => candidate is TsClassType or TsInterfaceType or TsGenericType)
            .ToList();
        // A member comparison only discriminates a union of object variants. A
        // plain interface such as `{ port: number }` can validly compare and
        // then assign `port`; narrowing its receiver to `never` makes that
        // ordinary control flow impossible to compile.
        if (discriminableCandidates.Count < 1 ||
            discriminableCandidates.Count != candidates.Count)
        {
            return null;
        }

        // A widened member such as `kind: string` is not a discriminant. Every
        // union variant must expose a literal member before a comparison can
        // exclude any variant from the receiver's control-flow type.
        if (discriminableCandidates.Any(candidate =>
                !TryGetReadableMemberType(candidate, memberAccess.MemberName, out var memberType) ||
                memberType is not TsLiteralType))
        {
            return null;
        }

        var matching = discriminableCandidates
            .Where(candidate => TryGetReadableMemberType(candidate, memberAccess.MemberName, out var memberType) &&
                                memberType is TsLiteralType &&
                                TsType.IsCompatibleWith(literalType, memberType) &&
                                TsType.IsCompatibleWith(memberType, literalType))
            .ToList();

        var nonMatching = discriminableCandidates
            .Where(candidate => !matching.Contains(candidate))
            .ToList();

        if (matching.Count == 0)
            return null;

        var narrowed = NormalizeUnion(matching);
        var excluded = NormalizeUnion(nonMatching);

        return comparesEqual
            ? new NullCheckNarrowing(symbol, null, sourceType, narrowed, excluded)
            : new NullCheckNarrowing(symbol, null, sourceType, excluded, narrowed);
    }

    private static bool TryGetExpressionLiteralType(ExpressionSyntax expression, out TsLiteralType literalType)
    {
        if (expression is LiteralExpressionSyntax literal)
        {
            var resolved = ResolveLiteralType(new LiteralTypeSyntax(literal.Token, literal.Range));
            if (resolved is TsLiteralType typedLiteral)
            {
                literalType = typedLiteral;
                return true;
            }
        }

        literalType = null!;
        return false;
    }

    private static bool TryGetPropertyNameLiteral(ExpressionSyntax expression, out string propertyName)
    {
        if (expression is LiteralExpressionSyntax { Token.Kind: TokenKind.StringLiteral } literal)
        {
            propertyName = literal.Token.Value?.ToString() ?? literal.Token.Text;
            return !string.IsNullOrEmpty(propertyName);
        }

        propertyName = string.Empty;
        return false;
    }

    private NullCheckNarrowing? TryGetTypePredicateNarrowing(ExpressionSyntax condition)
    {
        if (condition is not CallExpressionSyntax call ||
            call.Callee is not IdentifierExpressionSyntax callee ||
            _symbolTable.Lookup(callee.Name) is not FunctionSymbol function ||
            function.TypePredicateParameterName == null ||
            function.TypePredicateTargetType == null)
        {
            return null;
        }

        var parameterIndex = function.Parameters.FindIndex(parameter => parameter.Name == function.TypePredicateParameterName);
        if (parameterIndex < 0 || parameterIndex >= call.Arguments.Count)
        {
            return null;
        }

        var argument = call.Arguments[parameterIndex];
        if (argument is IdentifierExpressionSyntax identifier)
        {
            var symbol = _symbolTable.Lookup(identifier.Name);
            if (symbol is not (LocalSymbol or ParameterSymbol))
                return null;

            return new NullCheckNarrowing(
                symbol,
                null,
                symbol.Type,
                function.TypePredicateTargetType,
                symbol.Type);
        }

        if (argument is MemberAccessExpressionSyntax member &&
            GetMemberAccessPath(member) is { } accessPath)
        {
            var boundType = BindSilently(() => BindExpression(member).Type);
            return new NullCheckNarrowing(
                null,
                accessPath,
                boundType,
                function.TypePredicateTargetType,
                boundType);
        }

        return null;
    }

    private static bool TryGetIdentifierNullComparison(
        BinaryExpressionSyntax binary,
        out string identifierName,
        out bool equalityIsTrueWhenNull)
    {
        identifierName = string.Empty;
        equalityIsTrueWhenNull = false;

        var comparesEqual = binary.OperatorToken.Kind is TokenKind.DoubleEquals or TokenKind.TripleEquals;
        var comparesNotEqual = binary.OperatorToken.Kind is TokenKind.NotEquals or TokenKind.StrictNotEquals;
        if (!comparesEqual && !comparesNotEqual)
        {
            return false;
        }

        IdentifierExpressionSyntax? identifier = null;
        if (binary.Left is IdentifierExpressionSyntax left && IsNullishLiteral(binary.Right))
        {
            identifier = left;
        }
        else if (binary.Right is IdentifierExpressionSyntax right && IsNullishLiteral(binary.Left))
        {
            identifier = right;
        }

        if (identifier == null)
        {
            return false;
        }

        identifierName = identifier.Name;
        equalityIsTrueWhenNull = comparesEqual;
        return true;
    }

    private static bool TryGetMemberAccessNullComparison(
        BinaryExpressionSyntax binary,
        out MemberAccessExpressionSyntax accessExpression,
        out bool equalityIsTrueWhenNull)
    {
        accessExpression = null!;
        equalityIsTrueWhenNull = false;

        var comparesEqual = binary.OperatorToken.Kind is TokenKind.DoubleEquals or TokenKind.TripleEquals;
        var comparesNotEqual = binary.OperatorToken.Kind is TokenKind.NotEquals or TokenKind.StrictNotEquals;
        if (!comparesEqual && !comparesNotEqual)
        {
            return false;
        }

        if (binary.Left is MemberAccessExpressionSyntax left && IsNullishLiteral(binary.Right))
        {
            accessExpression = left;
        }
        else if (binary.Right is MemberAccessExpressionSyntax right && IsNullishLiteral(binary.Left))
        {
            accessExpression = right;
        }

        if (accessExpression == null)
        {
            return false;
        }

        equalityIsTrueWhenNull = comparesEqual;
        return true;
    }

    private static bool IsNullishLiteral(ExpressionSyntax expression) =>
        expression is LiteralExpressionSyntax literal && literal.Token.Kind == TokenKind.NullLiteral ||
        expression is IdentifierExpressionSyntax identifier && identifier.Name == "undefined";

    private static bool TryRemoveNullish(TsType type, out TsType nonNullType, NullishKinds kinds = NullishKinds.Both)
    {
        switch (type)
        {
            case TsNullableType nullable:
                if (TryRemoveNullish(nullable.ElementType, out var nullableElement, NullishKinds.Both))
                    nonNullType = nullableElement;
                else
                    nonNullType = nullable.ElementType;
                return true;
            case TsUnionType union:
                var narrowed = new List<TsType>();
                var changed = false;
                foreach (var candidate in union.Types)
                {
                    if (candidate is TsNullType && (kinds & NullishKinds.Null) != 0 ||
                        candidate is TsUndefinedType && (kinds & NullishKinds.Undefined) != 0)
                    {
                        changed = true;
                        continue;
                    }

                    if (candidate is TsNullableType nullableCandidate)
                    {
                        narrowed.Add(nullableCandidate.ElementType);
                        changed = true;
                        continue;
                    }

                    narrowed.Add(candidate);
                }

                if (!changed)
                {
                    nonNullType = type;
                    return false;
                }

                nonNullType = NormalizeUnion(narrowed);
                return true;
            default:
                nonNullType = type;
                return false;
        }
    }

    private BoundWhileStatement BindWhile(WhileStatementSyntax whileStmt)
    {
        // Back edge: what the body writes is unknown when the condition is first evaluated.
        KillWrittenIn(whileStmt.Condition, whileStmt.Body);
        var condition = BindExpression(whileStmt.Condition);
        ValidateCondition(condition, whileStmt.Condition.Range.Start);
        var whileNarrowings = DropNarrowingsWrittenIn(TryGetTruePathNullCheckNarrowings(whileStmt.Condition), whileStmt.Condition);
        _loopDepth++;
        _breakableDepth++;
        BoundNode body;
        try
        {
            body = whileNarrowings.Count > 0
                ? BindStatementWithTemporaryNarrowings(whileStmt.Body, whileNarrowings, useTrueType: true)
                : BindStatement(whileStmt.Body);
        }
        finally
        {
            _loopDepth--;
            _breakableDepth--;
        }
        return new BoundWhileStatement(condition, body);
    }

    private BoundDoWhileStatement BindDoWhile(DoWhileStatementSyntax doWhileStmt)
    {
        KillWrittenIn(doWhileStmt.Body, doWhileStmt.Condition);
        _loopDepth++;
        _breakableDepth++;
        BoundNode body;
        BoundNode condition;
        try
        {
            body = BindStatement(doWhileStmt.Body);
            condition = BindExpression(doWhileStmt.Condition);
            ValidateCondition(condition, doWhileStmt.Condition.Range.Start);
        }
        finally
        {
            _loopDepth--;
            _breakableDepth--;
        }
        return new BoundDoWhileStatement(body, condition);
    }

    private void ValidateCondition(BoundNode condition, SourceLocation location)
    {
        // JS-mode types (number, string, any, nullable, null) are truthy in
        // conditions the way TypeScript allows; TypeSharp's strict primitives
        // (int32, float64, …) still require an explicit bool.
        var type = WidenLiteralType(condition.Type);
        // RT-53: `a || b` / `a && b` carry an operand's type now; written directly as a condition they stay as lenient
        // as before. A stored `const both = u && v; if (both)` with strict int32/float64 is rejected like `if (u)`.
        bool allowed = condition is BoundBinaryExpression { Operator: TokenKind.PipePipe or TokenKind.AmpersandAmpersand } ||
                       type == TsType.Bool || type == TsType.Void ||
                       type is TsAnyType or TsNullableType or TsNullType or TsUndefinedType or TsUnionType ||
                       type == TsType.Number || type == TsType.String ||
                       type is TsArrayType or TsClassType or TsInterfaceType or TsFunctionType;
        if (!allowed)
        {
            _diagnostics.Error(
                $"Condition has type '{type}', expected 'bool'",
                location, DiagnosticCode.TS2016);
        }
    }

    private BoundNode BindFor(ForStatementSyntax forStmt)
    {
        _symbolTable.PushScope();
        using var promiseMask = new PromiseValueMask(this,
            OwnsPromiseValue(forStmt.Initializer) || OwnsPromiseValue(forStmt.Body));

        bool previousForHeader = _bindingForHeaderInitializer;
        _bindingForHeaderInitializer = forStmt.Initializer is VariableDeclarationSyntax or VariableDeclarationListSyntax;
        BoundNode? initializer;
        try { initializer = forStmt.Initializer != null ? BindStatement(forStmt.Initializer) : null; }
        finally { _bindingForHeaderInitializer = previousForHeader; }
        KillWrittenIn(forStmt.Condition, forStmt.Iterator, forStmt.Body);
        BoundNode? condition = forStmt.Condition != null ? BindExpression(forStmt.Condition) : null;
        BoundNode? iterator = forStmt.Iterator != null ? BindExpression(forStmt.Iterator) : null;
        var forNarrowings = forStmt.Condition != null
            ? DropNarrowingsWrittenIn(TryGetTruePathNullCheckNarrowings(forStmt.Condition), forStmt.Condition)
            : new List<NullCheckNarrowing>();
        _loopDepth++;
        _breakableDepth++;
        BoundNode body;
        try
        {
            body = forNarrowings.Count > 0
                ? BindStatementWithTemporaryNarrowings(forStmt.Body, forNarrowings, useTrueType: true)
                : BindStatement(forStmt.Body);
        }
        finally
        {
            _loopDepth--;
            _breakableDepth--;
        }

        _symbolTable.PopScope();

        return new BoundForStatement(initializer, condition, iterator, body);
    }

    private BoundBreakStatement BindBreak(BreakStatementSyntax breakStmt)
    {
        if (breakStmt.Label != null)
        {
            if (!_labels.Any(label => label.Name == breakStmt.Label))
                _diagnostics.Error($"Undefined label '{breakStmt.Label}'", breakStmt.Range.Start, DiagnosticCode.TS2016);
            return new BoundBreakStatement(breakStmt.Label);
        }
        if (_breakableDepth == 0)
        {
            _diagnostics.Error("'break' can only be used inside a loop or switch", breakStmt.Range.Start, DiagnosticCode.TS2016);
        }

        return new BoundBreakStatement();
    }

    private BoundContinueStatement BindContinue(ContinueStatementSyntax continueStmt)
    {
        if (continueStmt.Label != null)
        {
            var label = _labels.FirstOrDefault(candidate => candidate.Name == continueStmt.Label);
            if (label.Name == null)
                _diagnostics.Error($"Undefined label '{continueStmt.Label}'", continueStmt.Range.Start, DiagnosticCode.TS2016);
            else if (!label.IsLoop)
                _diagnostics.Error($"Label '{continueStmt.Label}' does not name an iteration statement", continueStmt.Range.Start, DiagnosticCode.TS2016);
            return new BoundContinueStatement(continueStmt.Label);
        }
        if (_loopDepth == 0)
        {
            _diagnostics.Error("'continue' can only be used inside a loop", continueStmt.Range.Start, DiagnosticCode.TS2016);
        }

        return new BoundContinueStatement();
    }

    private BoundNode BindLabelled(LabelledStatementSyntax labelled)
    {
        if (_labels.Any(label => label.Name == labelled.Label))
            _diagnostics.Error($"Duplicate label '{labelled.Label}'", labelled.Range.Start, DiagnosticCode.TS2016);

        bool isLoop = LabelsIterationStatement(labelled.Statement);
        _labels.Push((labelled.Label, isLoop));
        try { return new BoundLabelledStatement(labelled.Label, BindStatement(labelled.Statement)); }
        finally { _labels.Pop(); }
    }

    private static bool LabelsIterationStatement(StatementSyntax statement)
    {
        while (statement is LabelledStatementSyntax labelled)
            statement = labelled.Statement;
        return statement is WhileStatementSyntax or DoWhileStatementSyntax or ForStatementSyntax or ForOfStatementSyntax or ForInStatementSyntax;
    }

    private BoundThrowStatement BindThrow(ThrowStatementSyntax throwStmt)
    {
        var expr = BindExpression(throwStmt.Expression);
        return new BoundThrowStatement(expr);
    }

    private BoundTryStatement BindTry(TryStatementSyntax tryStmt)
    {
        var tryBlock = BindStatement(tryStmt.TryBlock);

        Symbol? catchSym = null;
        BoundNode? catchBlock = null;
        if (tryStmt.CatchBlock != null)
        {
            _symbolTable.PushScope();
            using var promiseMask = new PromiseValueMask(this, tryStmt.CatchVariable == PromiseValueName);
            if (tryStmt.CatchVariable != null)
            {
                // RT-12: an unannotated catch variable is `any` (member access of everything stays
                // legal; `instanceof` narrows it); `catch (e: unknown)` still needs narrowing.
                var catchType = tryStmt.CatchType != null ? ResolveType(tryStmt.CatchType) : TsType.Any;
                catchSym = new LocalSymbol(tryStmt.CatchVariable, catchType, tryStmt.CatchBlock.Range);
                DefineWithDepth(catchSym);
            }
            catchBlock = BindStatement(tryStmt.CatchBlock);
            _symbolTable.PopScope();
        }

        BoundNode? finallyBlock = null;
        if (tryStmt.FinallyBlock != null)
        {
            finallyBlock = BindStatement(tryStmt.FinallyBlock);
        }

        return new BoundTryStatement(tryBlock, catchSym, catchBlock, finallyBlock);
    }

    private BoundExpressionStatement BindExpressionStatement(ExpressionStatementSyntax exprStmt)
    {
        var expr = BindExpression(exprStmt.Expression);
        return new BoundExpressionStatement(expr);
    }

    // Expressions
    public BoundNode BindExpression(ExpressionSyntax expr)
    {
        return expr switch
        {
            LiteralExpressionSyntax lit => BindLiteral(lit),
            IdentifierExpressionSyntax id => BindIdentifier(id),
            BinaryExpressionSyntax bin => BindBinary(bin),
            UnaryExpressionSyntax unary => BindUnary(unary),
            CallExpressionSyntax call => BindCall(call),
            MemberAccessExpressionSyntax member => BindMemberAccess(member),
            AssignmentExpressionSyntax assign => BindAssignment(assign),
            ConditionalExpressionSyntax cond => BindConditional(cond),
            SequenceExpressionSyntax seq => new BoundSequenceExpression(seq.Expressions.Select(BindExpression).ToList()),
            NewExpressionSyntax newExpr => BindNew(newExpr),
            ThisExpressionSyntax thisExpr => BindThis(thisExpr),
            OmittedExpressionSyntax omitted => BindOmitted(omitted),
            SuperExpressionSyntax superExpr => BindSuper(superExpr),
            AwaitExpressionSyntax awaitExpr => BindAwait(awaitExpr),
            ObjectLiteralExpressionSyntax objLit => BindObjectLiteral(objLit),
            ArrayLiteralExpressionSyntax arrLit => BindArrayLiteral(arrLit),
            IndexExpressionSyntax indexExpr => StaticBracket(indexExpr) is { } named
                ? BindMemberAccess(named)
                : BindIndexExpression(indexExpr),
            LambdaExpressionSyntax lambda => BindInlineLambda(lambda),
            ClassExpressionSyntax classExpression => BindClassExpression(classExpression),
            AsExpressionSyntax asExpr => BindAsExpression(asExpr),
            SatisfiesExpressionSyntax satisfiesExpr => BindSatisfiesExpression(satisfiesExpr),
            TypeofExpressionSyntax typeofExpr => BindTypeof(typeofExpr),
            VoidExpressionSyntax voidExpr => BindVoid(voidExpr),
            DeleteExpressionSyntax deleteExpr => BindDelete(deleteExpr),
            SpreadExpressionSyntax spread => BindSpread(spread),
            RegexLiteralExpressionSyntax regex => BindRegexLiteral(regex),
            TemplateObjectSyntax templateObject => new BoundTemplateObject(templateObject.Segments),
            TemplatePartSyntax templatePart => BindTemplatePart(templatePart),
            NonNullAssertionSyntax nonNull => BindNonNullAssertion(nonNull),
            _ => throw new InvalidOperationException($"Unexpected expression type: {expr.NodeType}")
        };
    }

    private BoundNode BindTemplatePart(TemplatePartSyntax part)
    {
        var value = new BoundCastExpression(BindExpression(part.Expression), TsType.String);

        // Compound templates already stringify through their synthetic '+'.
        // A standalone part needs one concat because bound casts are erased.
        return part.IsStandalone
            ? new BoundBinaryExpression(new BoundLiteralExpression("", TsType.String),
                TokenKind.Plus, value, TsType.String)
            : value;
    }

    private BoundLiteralExpression BindLiteral(LiteralExpressionSyntax lit)
    {
        TsType type;
        object? value;

        switch (lit.Token.Kind)
        {
            case TokenKind.IntegerLiteral:
                if (lit.Token.Value is BigInteger bi)
                {
                    value = bi;
                    type = new TsLiteralType(value, TsType.BigInt);
                }
                else if (lit.Token.Value is ulong ul)
                {
                    value = ul;
                    type = new TsLiteralType(
                        value,
                        lit.Token.Text.EndsWith("n", StringComparison.Ordinal) ? TsType.BigInt : TsType.UInt64);
                }
                else if (lit.Token.Value is long l)
                {
                    if (l >= int.MinValue && l <= int.MaxValue)
                    {
                        value = (int)l;
                        type = new TsLiteralType(value, TsType.Int32);
                    }
                    else
                    {
                        value = l;
                        type = new TsLiteralType(value, TsType.Int64);
                    }
                }
                else if (lit.Token.Value is double d)
                {
                    var l2 = TypeSharp.Syntax.NumericConversion.SaturatingToInt64(d);
                    if (l2 >= int.MinValue && l2 <= int.MaxValue)
                    {
                        value = (int)l2;
                        type = new TsLiteralType(value, TsType.Int32);
                    }
                    else
                    {
                        value = l2;
                        type = new TsLiteralType(value, TsType.Int64);
                    }
                }
                else if (lit.Token.Value is int i)
                {
                    value = i;
                    type = new TsLiteralType(value, TsType.Int32);
                }
                else
                {
                    value = 0;
                    type = new TsLiteralType(value, TsType.Int32);
                }
                break;
            case TokenKind.FloatLiteral:
                if (lit.Token.Value is decimal decVal)
                {
                    value = decVal;
                    type = new TsLiteralType(value, TsType.Decimal);
                }
                else
                {
                    value = lit.Token.Value ?? 0.0;
                    type = new TsLiteralType(value, TsType.Number);
                }
                break;
            case TokenKind.StringLiteral:
                value = lit.Token.Value ?? "";
                type = new TsLiteralType(value, TsType.String);
                break;
            case TokenKind.TrueLiteral:
            case TokenKind.FalseLiteral:
                value = lit.Token.Kind == TokenKind.TrueLiteral;
                type = new TsLiteralType(value, TsType.Bool);
                break;
            case TokenKind.NullLiteral:
                type = TsType.Null;
                value = null;
                break;
            default:
                type = TsType.Void;
                value = null;
                break;
        }

        return new BoundLiteralExpression(value, type) { IsTemplateText = lit.Token.IsTemplateText };
    }

    private bool IsProvenObjectNamespace(Symbol symbol) =>
        ReferenceEquals(symbol, _builtinObjectNamespace) ||
        symbol is LocalSymbol local && _objectNamespaceAliases.Contains(local);

    private BoundNode BindIdentifier(IdentifierExpressionSyntax id)
    {
        var symbol = _symbolTable.Lookup(id.Name);
        if (symbol == null)
        {
            switch (id.Name)
            {
                case "Object":
                    return new BoundVariableExpression(_builtinObjectNamespace);
                case "undefined":
                    return new BoundLiteralExpression(null, TsType.Undefined);
                case "Infinity":
                    return new BoundLiteralExpression(double.PositiveInfinity, TsType.Number);
                case "NaN":
                    return new BoundLiteralExpression(double.NaN, TsType.Number);
            }

            _diagnostics.Error($"Undefined symbol: '{id.Name}'", id.Range.Start);
            return new BoundVariableExpression(
                new LocalSymbol(id.Name, TsType.Void, id.Range));
        }

        if (symbol is ModuleSymbol namespaceValue)
        {
            _diagnostics.Error(
                $"Namespace import '{namespaceValue.Name}' can only be used to access its exported members",
                id.Range.Start);
            return new BoundLiteralExpression(null, TsType.Any);
        }

        if (symbol is ClassSymbol cls && _errorOwners.TryGetValue(cls.ClassType, out var errorOwner) && errorOwner.Base != null)
            ErrorSubclass("class values are not supported; use an exact direct construction", id);

        if (symbol is EnumSymbol)
        {
            _diagnostics.Error($"Unsupported enum value access: '{id.Name}' has no runtime enum object", id.Range.Start);
            return new BoundVariableExpression(symbol);
        }

        var tdzRead = !_bindingAssignmentTarget && MarkEarlyLambdaRead(symbol);
        RegisterPossibleCapture(symbol);
        if (!_bindingAssignmentTarget &&
            symbol is LocalSymbol { DeclaredWithoutInitializer: true, HasKnownAssignment: false } local)
        {
            _readsOfNeverInitializedLocals.Add((local, id.Range.Start));
        }
        // Ciclo 10 (W, W-3): una función referenciada como valor se tipa como
        // función (parámetros + retorno); Symbol.Type sigue siendo el retorno.
        if (symbol is FunctionSymbol funcSym)
            return new BoundVariableExpression(symbol, FunctionTypeOf(funcSym.Parameters, funcSym.Type, funcSym.HasDynamicSignature))
            {
                IsNativeBigIntRoot = ReferenceEquals(symbol, _builtinBigInt),
                IsNativeStringRoot = ReferenceEquals(symbol, _builtinStringConversion),
                NativeNumberOrigin = ReferenceEquals(symbol, _builtinNumberConversion) ? NumberOrigin.LoadNumber : NumberOrigin.None
            };
        return new BoundVariableExpression(symbol) { TdzRead = tdzRead };
    }

    private bool PushLambdaInit((List<SyntaxNode> List, int Index) pos)
    {
        _lambdaInitStack.Add(pos);
        return true;
    }

    private void RegisterLambdaPositions(List<SyntaxNode> statements)
    {
        for (int i = 0; i < statements.Count; i++)
        {
            if (statements[i] is VariableDeclarationSyntax { Initializer: LambdaExpressionSyntax } single)
                _lambdaDeclPos[single] = (statements, i);
            else if (statements[i] is VariableDeclarationListSyntax list)
                foreach (var declaration in list.Declarations)
                    if (declaration.Initializer is LambdaExpressionSyntax)
                        _lambdaDeclPos[declaration] = (statements, i);
        }
    }

    // `let a = () => b(); let b = ...`: the read sits in the deferred body of arrow `a`, and between `a` and `b`
    // only function values are created, so nothing can call `a` before `b` is initialised.
    private bool IsDeferredForwardRead((List<SyntaxNode> List, int Index)? pending)
    {
        if (pending is not { } target)
            return false;
        for (int s = _lambdaInitStack.Count - 1; s >= 0; s--)
        {
            var (list, from) = _lambdaInitStack[s];
            if (!ReferenceEquals(list, target.List))
                continue;
            if (from >= target.Index)
                return false;
            for (int k = from + 1; k < target.Index; k++)
                if (list[k] is not (FunctionDeclarationSyntax or VariableDeclarationSyntax { Initializer: LambdaExpressionSyntax }))
                    return false;
            return true;
        }
        return false;
    }

    // Statements that cannot call a function: declarations, function-valued lets, literal initialisers.
    // Assumes decorators have no runtime effect in this compiler;
    // revisit this whitelist if decorators ever gain runtime IR.
    private static bool IsInertStatement(SyntaxNode node) => node switch
    {
        FunctionDeclarationSyntax or InterfaceDeclarationSyntax or TypeAliasDeclarationSyntax or EnumDeclarationSyntax
            or ImportDeclarationSyntax or ExportDeclarationSyntax => true,
        VariableDeclarationSyntax v => v.Initializer is null or LambdaExpressionSyntax or LiteralExpressionSyntax,
        ClassDeclarationSyntax c => c.Decorators.Count == 0 &&
            !c.Members.Any(m => m is StaticBlockSyntax or FieldDeclarationSyntax { IsStatic: true }),
        _ => false
    };

    private static bool IsInertPrefix((List<SyntaxNode> List, int Index) pos)
    {
        for (int k = 0; k < pos.Index; k++)
            if (!IsInertStatement(pos.List[k]))
                return false;
        return true;
    }

    // RT-58: a read of a hoisted `let` arrow that can execute before its initialiser: textually before the
    // declaration (still pending), or inside a function declaration / method / const arrow body (those are
    // hoisted and can be called early). Arrows and other expressions after the declaration cannot run early.
    // Returns true when the read needs an explicit check; callee reads clear it again in BindCall.
    private bool MarkEarlyLambdaRead(Symbol symbol)
    {
        if (symbol is not LocalSymbol { IsHoistedLambda: true } local)
            return false;
        _lambdaSymbolPos.TryGetValue(local, out var pos);
        bool inHoistedBody = _hoistedBodyDepths.Count > 0 && _symbolFunctionDepth.TryGetValue(local, out int declaredDepth) &&
            _hoistedBodyDepths[^1] > declaredDepth;
        // Nothing executes before the declaration, so no hoisted body can run early.
        bool cannotRunEarly = pos is { } p && IsInertPrefix(p);
        bool early = _pendingLambdaSymbols.TryGetValue(local, out var pendingPos)
            ? !IsDeferredForwardRead(pendingPos) && !(inHoistedBody && cannotRunEarly)
            : inHoistedBody && !cannotRunEarly;
        if (early)
            local.NeedsTdzInit = true;
        return early;
    }

    private BoundBinaryExpression BindBinary(BinaryExpressionSyntax bin, TsType? expected = null)
    {
        if (bin.OperatorToken.Kind == TokenKind.InstanceofKeyword)
            return BindDeclaredInstanceof(bin);
        var left = BindExpression(bin.Left);
        var rightExpected = expected;
        if (rightExpected == null && bin.OperatorToken.Kind == TokenKind.QuestionQuestion && MayBeNullish(left.Type))
            rightExpected = ContextualTypeForNullishRight(bin.Right, NonNullishPart(left.Type));
        var right = BindRightOperand(bin, rightExpected);
        var leftType = left.Type;
        var rightType = right.Type;
        if (bin.OperatorToken.Kind is TokenKind.PipePipe or TokenKind.AmpersandAmpersand or TokenKind.QuestionQuestion && !HasLiteralMember(expected))
        {
            // RT-53: like `c ? 1 : 2`, a fresh literal operand does not make a literal union (`c && 1 || 2` is a number).
            if (IsFreshLiteralOperand(left)) leftType = WidenLiteralType(leftType);
            if (IsFreshLiteralOperand(right)) rightType = WidenLiteralType(rightType);
        }
        var resultType = InferBinaryResultType(leftType, rightType, bin.OperatorToken.Kind);

        if (resultType == TsType.Void && left.Type != TsType.Void && right.Type != TsType.Void)
        {
            _diagnostics.Error(
                $"Operator '{bin.OperatorToken.Text}' cannot be applied to types '{left.Type}' and '{right.Type}'",
                bin.OperatorToken.Location);
        }

        return new BoundBinaryExpression(left, bin.OperatorToken.Kind, right, resultType)
        {
            // Keep source provenance: bound assertions can otherwise look like direct literals.
            IsOrdinarySourcePlus = bin.IsOrdinarySourcePlus,
            HasOrdinaryInReceiver = bin.OperatorToken.Kind == TokenKind.InKeyword &&
                bin.Right is ObjectLiteralExpressionSyntax literal && right is BoundObjectLiteralExpression &&
                literal.Properties.All(property => property.GetType() == typeof(ObjectPropertySyntax) &&
                    property.IsTextualDataProperty && !string.Equals(property.Key, "__proto__", StringComparison.Ordinal)),
        };
    }

    private BoundNode BindRightOperand(BinaryExpressionSyntax binary, TsType? expected = null)
    {
        if (binary.OperatorToken.Kind is not (TokenKind.AmpersandAmpersand or TokenKind.PipePipe))
        {
            return BindBranch(binary.Right, expected);
        }

        bool isAnd = binary.OperatorToken.Kind == TokenKind.AmpersandAmpersand;
        var narrowings = (isAnd
                ? TryGetTruePathNullCheckNarrowings(binary.Left)
                : TryGetFalsePathNullCheckNarrowings(binary.Left))
            .Where(n => !(isAnd ? n.TrueType : n.FalseType).Equals(n.OriginalType))
            .ToList();
        if (narrowings.Count == 0)
        {
            return BindBranch(binary.Right, expected);
        }

        // RT-46: the expected type also reaches a fresh literal on the narrowed right side (`x || [1, 2]`, x: number[] | null).
        return BindWithTemporaryNarrowings(narrowings, isAnd, () => BindBranch(binary.Right, expected));
    }

    private BoundNode BindExpressionWithTemporaryType(ExpressionSyntax expression, Symbol symbol, TsType type)
    {
        var previous = NarrowSymbol(symbol, type);
        try
        {
            return BindExpression(expression);
        }
        finally
        {
            RestoreSymbol(previous);
        }
    }

    private BoundNode BindExpressionWithTemporaryTypes(
        ExpressionSyntax expression,
        IReadOnlyList<(Symbol Symbol, TsType Type)> types)
    {
        var previous = new List<SymbolNarrowSave>();
        foreach (var item in types)
            previous.Add(NarrowSymbol(item.Symbol, item.Type));

        try
        {
            return BindExpression(expression);
        }
        finally
        {
            for (int i = previous.Count - 1; i >= 0; i--)
                RestoreSymbol(previous[i]);
        }
    }

    private BoundNode BindExpressionWithTemporaryNarrowings(
        ExpressionSyntax expression,
        IReadOnlyList<NullCheckNarrowing> narrowings,
        bool useTrueType,
        TsType? expected = null)
    {
        return BindWithTemporaryNarrowings(narrowings, useTrueType, () => BindBranch(expression, expected));
    }

    private BoundNode BindUnary(UnaryExpressionSyntax unary)
    {
        bool writesOperand = unary.OperatorToken.Kind is TokenKind.PlusPlus or TokenKind.MinusMinus;
        var operand = writesOperand
            ? BindWriteTarget(unary.Operand)
            : BindExpression(unary.Operand);
        if (writesOperand)
        {
            MarkIndexReferenceRoot(operand);
            RecordInstanceofOriginWrite(operand);
            ReportUnsupportedIncrementTarget(unary, operand);
        }
        var resultType = InferUnaryResultType(operand.Type, unary.OperatorToken.Kind);

        return new BoundUnaryExpression(unary.OperatorToken.Kind, operand, unary.IsPrefix, resultType);
    }

    // ++/-- can only write to a local/parameter, a field (static or not),
    // a property without accessors, or an element. Anything else would
    // silently do nothing in the IR, so it is a compile error here.
    // Precedence: null-conditional first (generic message), then the exact
    // readonly predicate mirrored from BindAssignment (readonly message),
    // then properties with accessors (generic message).
    private void ReportUnsupportedIncrementTarget(UnaryExpressionSyntax unary, BoundNode operand)
    {
        // Ciclo 9 (T, §2.3): `++`/`--` sobre una `const` local es un error,
        // igual que la asignación (`BindAssignment`, mismo mensaje). Solo
        // `LocalSymbol` tiene `IsConst`; un parámetro nunca es `const`.
        if (operand is BoundVariableExpression { Symbol: LocalSymbol local } && local.IsConst)
        {
            _diagnostics.Error($"Cannot assign to const variable '{local.Name}'", unary.OperatorToken.Location);
            return;
        }

        if (operand is BoundVariableExpression { Symbol: LocalSymbol nativeLocal } && _nativeEncoderLocals.Contains(nativeLocal))
        {
            _diagnostics.Error("Cannot increment or decrement an inferred native TextEncoder local", unary.OperatorToken.Location);
            return;
        }

        if (operand is BoundVariableExpression { Symbol: LocalSymbol or ParameterSymbol })
            return;

        if (operand is BoundMemberAccessExpression member)
        {
            if (member.IsNullConditional)
            {
                _diagnostics.Error(
                    $"Operator '{unary.OperatorToken.Text}' requires a variable, field or element",
                    unary.OperatorToken.Location);
                return;
            }

            bool isReadonly = member.Member switch
            {
                FieldSymbol field => field.IsReadonly,
                PropertySymbol property => property.IsReadonly || property.HasGetter && !property.HasSetter,
                _ => false
            };
            if (isReadonly)
            {
                _diagnostics.Error(
                    $"Cannot assign to readonly member '{member.Member.Name}'",
                    unary.OperatorToken.Location);
                return;
            }

            if (member.Member is FieldSymbol)
                return;
            if (member.Member is PropertySymbol { HasGetter: true, HasSetter: true })
                return;
            if (member.Member is PropertySymbol prop && !prop.HasGetter && !prop.HasSetter && !prop.IsStatic)
                return;

            _diagnostics.Error(
                $"Operator '{unary.OperatorToken.Text}' requires a variable, field or element",
                unary.OperatorToken.Location);
            return;
        }

        if (operand is BoundIndexExpression index)
        {
            if (index.IsNullConditional)
            {
                _diagnostics.Error(
                    $"Operator '{unary.OperatorToken.Text}' requires a variable, field or element",
                    unary.OperatorToken.Location);
            }
            return;
        }

        _diagnostics.Error(
            $"Operator '{unary.OperatorToken.Text}' requires a variable, field or element",
            unary.OperatorToken.Location);
    }

    // No source annotation or managed declaration can name this inference identity.
    private sealed class NativeTextEncoderType : TsType
    {
        public override string Name => "TextEncoder";
        public override bool IsValueType => false;
        public override bool IsReferenceType => true;
        public override bool Equals(TsType? other) => ReferenceEquals(this, other);
        public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
    }

    // The ordinary binder visits variable declarations in source order.
    // A lexical declaration in a surrounding scope must still suppress the
    // fallback before its initializer/slot has been entered in SymbolTable.
    private bool _pendingLexicalTextEncoder;
    private static bool DeclaresTextEncoderValue(SyntaxNode statement) => statement switch
    {
        VariableDeclarationSyntax { Name: "TextEncoder" } => true,
        VariableDeclarationListSyntax list => list.Declarations.Any(d => d.Name == "TextEncoder"),
        DestructuringVariableDeclarationSyntax destructuring => destructuring.Elements.Any(e => e.Name == "TextEncoder"),
        _ => false
    };

    private readonly NativeTextEncoderType _nativeTextEncoder = new();
    private MethodSymbol _nativeTextEncode = null!;
    private readonly HashSet<LocalSymbol> _nativeEncoderLocals = new(ReferenceEqualityComparer.Instance);

    private bool IsDirectTextEncoderReceiver(BoundNode receiver) => receiver switch
    {
        BoundNewExpression { IsNativeTextEncoder: true } => true,
        BoundVariableExpression { Symbol: LocalSymbol local } => _nativeEncoderLocals.Contains(local),
        _ => false
    };

    // RT-12b: the ES5 idiom `Object.setPrototypeOf(this, X.prototype)` at the top of an Error
    // subclass constructor. Class instances already carry their class, so it is accepted as a no-op.
    private bool IsConstructorPrototypeIdiom(CallExpressionSyntax call) =>
        _inConstructor && !call.IsNullConditional && call.TypeArguments.Count == 0 &&
        call.Callee is MemberAccessExpressionSyntax { MemberName: "setPrototypeOf", IsNullConditional: false,
            Object: IdentifierExpressionSyntax { Name: "Object" } } &&
        _symbolTable.Lookup("Object") == null &&
        call.Arguments is [ThisExpressionSyntax, MemberAccessExpressionSyntax { MemberName: "prototype", IsNullConditional: false,
            Object: IdentifierExpressionSyntax }];

    private BoundNode BindCall(CallExpressionSyntax call)
    {
        if (IsConstructorPrototypeIdiom(call))
            return new BoundLiteralExpression(null, TsType.Void);
        var bound = BindCallCore(call);
        // A plain call of an uninitialised let arrow fails in the call-failure branch (zero cost); the
        // explicit check is only for value reads and optional calls.
        if (bound is BoundCallExpression { Callee: BoundVariableExpression { TdzRead: true } tdzCallee } && !call.IsNullConditional)
            tdzCallee.TdzRead = false;
        if (bound is BoundCallExpression boundCall)
        {
            boundCall.ContinuesChain = call.ContinuesChain;
            boundCall.CalleeEndsChain = !call.ContinuesChain && !call.IsNullConditional &&
                OptionalChain.IsRoot(call.Callee) && OptionalChain.HasOptionalLink(call.Callee);
        }
        return bound;
    }

    private BoundNode BindCallCore(CallExpressionSyntax call)
    {
        bool tagged = call is TaggedTemplateSyntax;
        int firstCallDiagnostic = _diagnostics.All.Count;
        if (!tagged && TryBindHasOwnProperty(call) is { } hasOwnProperty)
            return hasOwnProperty;
        var superMethod = SuperMethodCallee(call, call.Callee);
        if (superMethod != null)
            _superMethodCall = (SuperExpressionSyntax)superMethod.Object;
        else if (CastSuperCallee(call) is { } wrapped)
            _castSuperCall = (SuperExpressionSyntax)wrapped.Object;
        else if (!tagged && !call.IsNullConditional && call.Callee is SuperExpressionSyntax { WasParenthesized: false } constructorCallee)
            _superConstructorCall = constructorCallee;
        var calleeSyntax = superMethod ?? StaticBracket(call.Callee) ?? call.Callee;
        var callee = calleeSyntax is not MemberAccessExpressionSyntax && IsDirectEnumReference(calleeSyntax)
            ? RejectEnumReference(calleeSyntax, NumberConstantUse.Call)
            : calleeSyntax is MemberAccessExpressionSyntax member
            ? BindMemberAccess(member,
                allowBuiltinNumberStaticCall: !tagged && !call.IsNullConditional && !member.IsNullConditional
                    && call.TypeArguments.Count == 0
                    && member.MemberName is ("parseInt" or "parseFloat" or "isFinite" or "isNaN" or "isSafeInteger" or "isInteger")
                    && call.Arguments.All(arg => arg is not SpreadExpressionSyntax),
                constantUse: NumberConstantUse.Call, taggedReceiver: tagged,
                allowTextEncoderCall: !tagged && !call.IsNullConditional && !member.IsNullConditional &&
                    call.TypeArguments.Count == 0 && call.Arguments.All(arg => arg is not SpreadExpressionSyntax))
            : BindExpression(call.Callee);
        MarkIndexReferenceRoot(callee);
        var superTarget = superMethod != null ? ResolveSuperCall(callee, superMethod, firstCallDiagnostic) : null;
        if (superTarget != null)
            _superCalls.Add(superTarget);

        if (callee is BoundMemberAccessExpression nativeMember && ReferenceEquals(nativeMember.Member, _nativeTextEncode))
        {
            var args = BindCallArguments(call.Arguments, null);
            ValidateCallArguments(args, _nativeTextEncode.Parameters.Select(ToCallParameter).ToList(), call.Range.Start);
            if (args.Any(arg => !TsType.String.Equals(arg.Type) &&
                    arg.Type is not TsLiteralType { BaseType: TsPrimitiveType { Name: "string" } }))
                _diagnostics.Error("TextEncoder.encode accepts zero arguments or one primitive string", call.Range.Start);
            return new BoundCallExpression(callee, args, _nativeTextEncode.Type) { IsNativeTextEncode = true };
        }


        TsType returnType = tagged && callee.Type is TsAnyType ? TsType.Any : TsType.Void;
        List<CallParameter>? expectedParams = null;
        IReadOnlyList<TsTypeParameter> genericParameters = Array.Empty<TsTypeParameter>();
        IReadOnlyList<TsFunctionType> overloads = Array.Empty<TsFunctionType>();

        if (!tagged && callee is BoundVariableExpression { Symbol: ClassSymbol { Name: "Array" } arrayClass })
        {
            var args = BindCallArguments(call.Arguments, null);
            return new BoundArrayConstructionExpression(args, new TsArrayType(TsType.Any))
            {
                PacksNativeSpread = !call.IsNullConditional && ReferenceEquals(arrayClass, _builtinArrayNamespace)
                    && args.Any(arg => arg is BoundSpreadExpression)
            };
        }

        // Ciclo 10 (W, W-6): llamar a una clase sin `new` es un error de
        // compilación; en ejecución el guarda de InvokeCallable lanza.
        // Array(...) retorna antes por su rama propia; String/Boolean/BigInt/
        // Number son FunctionSymbol (conversiones globales), no ClassSymbol.
        // Desviación del plan (§2.3 W-6): el fragmento del plan dejaba
        // `returnType` en `Void`, pero entonces `return C(42)` desde
        // `main(): int32` añade ADEMÁS el diagnóstico en cascada
        // "Cannot return 'void'..." (BindReturn, Binder.cs:1887) y el test
        // §3.40 ("exactamente 1 error") no se cumple (medido: 2 errores).
        // La corrección mínima es tipar la llamada errónea como `any`
        // (recuperación de error estándar: IsCompatibleWith(any, T) es
        // siempre true), así que solo queda el diagnóstico de clase.
        if (callee is BoundVariableExpression { Symbol: ClassSymbol cls })
        {
            _diagnostics.Error($"Class '{cls.Name}' cannot be invoked without 'new'", call.Range.Start);
            returnType = TsType.Any;
        }

        if (callee is BoundVariableExpression varExpr && varExpr.Symbol is FunctionSymbol funcSym)
        {
            returnType = funcSym.Type;
            genericParameters = funcSym.TypeParameters;
            overloads = funcSym.Overloads;
            expectedParams = funcSym.HasDynamicSignature || overloads.Count > 0
                ? null
                : funcSym.Parameters.Select(ToCallParameter).ToList();
        }
        else if (callee is BoundMemberAccessExpression memberExpr && memberExpr.Member is MethodSymbol methodSym)
        {
            // Ciclo 10 (W): esta rama va ANTES que la rama TsFunctionType de
            // abajo, a propósito. Tras W-4 un acceso a método lleva tipo
            // TsFunctionType como tipo de la expresión, así que la rama por
            // tipo robaría las llamadas directas a métodos: perdería los
            // genericParameters (las llamadas genéricas explícitas
            // diagnosticarían "Type arguments can only be used...") y
            // construiría expectedParams = [] en vez de null para métodos
            // sin parámetros (los builtins de aridad variable diagnosticarían
            // "Expected 0 argument(s)..."). La rama por símbolo conserva el
            // comportamiento de la base para la llamada directa; la rama por
            // tipo queda para alias, locales y campos/propiedades.
            returnType = methodSym.Type;
            genericParameters = methodSym.TypeParameters;
            expectedParams = methodSym.Parameters.Count > 0 || tagged && methodSym.HasManagedBody
                ? methodSym.Parameters.Select(ToCallParameter).ToList()
                : null;
            // fromEntries gets the pair-array shape as expected type so a literal of tuples binds.
            if (methodSym is { DeclaringClassName: "<object-keys>", Name: "fromEntries" } &&
                call.Arguments is [ArrayLiteralExpressionSyntax])
                expectedParams = [new CallParameter("entries",
                    new TsArrayType(new TsTupleType([TsType.String, TsType.Any])), false, false)];
        }
        else if (callee.Type is TsFunctionType fnType)
        {
            returnType = fnType.ReturnType;
            // (1): un builtin de aridad flexible por alias no valida aridad,
            // igual que por llamada directa (rama MethodSymbol tras D4, y rama
            // FunctionSymbol con HasDynamicSignature). Una función declarada
            // con 0 parámetros sigue diagnosticando (la marca es false).
            expectedParams = fnType.HasDynamicSignature
                ? null
                : fnType.Parameters.Select(ToCallParameter).ToList();
        }
        else if (callee is BoundMemberAccessExpression anyMemberExpr
            && (anyMemberExpr.Member is FieldSymbol or PropertySymbol)
            && anyMemberExpr.Type is TsAnyType)
        {
            // Ciclo 10 (W, W-5): llamar al valor de un campo/propiedad de tipo
            // `any` produce `any`, como llamar a una variable `any`. Sin esta
            // rama el retorno quedaba en `Void` y toda llamada diagnosticaba.
            returnType = TsType.Any;
            expectedParams = null;
        }
        else if (callee is BoundVariableExpression { Symbol: LocalSymbol or ParameterSymbol } && callee.Type is TsAnyType)
        {
            // Calling an `any` local or parameter (including a destructured element such as
            // the handler of `[name, handler]`) yields `any`, like calling an `any` member.
            returnType = TsType.Any;
            expectedParams = null;
        }
        else if (callee is BoundSuperExpression superExpr && superExpr.BaseClass.Constructor != null)
        {
            returnType = TsType.Void;
            expectedParams = superExpr.BaseClass.Constructor.Parameters
                .Select(ToCallParameter)
                .ToList();
        }

        var genericArguments = new Dictionary<string, TsType>(StringComparer.Ordinal);
        ApplyExplicitGenericArguments(call, genericParameters, genericArguments);
        var boundArgs = BindCallArguments(call.Arguments, expectedParams, genericArguments, genericParameters,
            expectedParams == null ? BuiltinArrayArgumentContext(callee) : null);
        ApplyInferredGenericConstraints(genericParameters, genericArguments, call.Range.Start);
        if (overloads.Count > 0 && !boundArgs.Any(arg => arg is BoundSpreadExpression))
        {
            if (TrySelectOverload(boundArgs, overloads, out var selectedOverload))
            {
                returnType = selectedOverload.ReturnType;
            }
            else
            {
                _diagnostics.Error(
                    $"No overload matches call with argument types ({string.Join(", ", boundArgs.Select(arg => arg.Type.Name))})",
                    call.Range.Start);
            }
        }
        else if (expectedParams != null && !boundArgs.Any(arg => arg is BoundSpreadExpression))
        {
            var substitutedParams = expectedParams
                .Select(p => p with { Type = TsType.Substitute(p.Type, genericArguments) })
                .ToList();
            ValidateCallArguments(boundArgs, substitutedParams, call.Range.Start, allowIgnoredTrailing: tagged);
        }

        BoundTaggedReference? reference = null;
        if (tagged)
        {
            reference = callee switch
            {
                BoundIndexExpression { IsNullConditional: false } index when !IsProvenNativeStringRawRoot(index.Object) &&
                    index.Object.Type is TsAnyType or TsClassType or TsInterfaceType
                    => new(index.Object, index.Index, null, true),
                BoundMemberAccessExpression { IsNullConditional: false, IsNativeStringFactory: false } access
                    when access.Member is FieldSymbol { IsStatic: false } or PropertySymbol { IsStatic: false } &&
                    access.Object.Type is TsAnyType or TsClassType or TsInterfaceType
                    => new(access.Object, null, access.Member is FieldSymbol field ? field.RuntimeName ?? field.Name :
                        ((PropertySymbol)access.Member).RuntimeName ?? access.Member.Name,
                        access.Member is not PropertySymbol { HasGetter: true }),
                _ => null
            };
            if (reference != null) _taggedReferences.Add(reference);
        }

        if (!tagged && callee is BoundMemberAccessExpression
            { Member: MethodSymbol { DeclaringClassName: "<object-keys>" } objectStatic } &&
            !boundArgs.Any(arg => arg is BoundSpreadExpression))
            returnType = ObjectStaticResultType(objectStatic.Name, boundArgs, returnType, call.Range.Start);

        var boundReturnType = TsType.Substitute(returnType, genericArguments);
        if (WrapsChainResult(call) && boundReturnType is not TsNullableType)
            boundReturnType = new TsNullableType(boundReturnType);
        var boundCall = new BoundCallExpression(callee, boundArgs, boundReturnType, call.IsNullConditional)
        {
            IsTagged = tagged,
            TaggedReference = reference,
            IsDirectIdentifierCall = !tagged && !call.IsNullConditional && call.TypeArguments.Count == 0 &&
                call.Callee is IdentifierExpressionSyntax,
            IsDirectNativeString = !tagged && !call.IsNullConditional && call.TypeArguments.Count == 0 &&
                call.Callee is IdentifierExpressionSyntax &&
                callee is BoundVariableExpression { Symbol: FunctionSymbol symbol } &&
                ReferenceEquals(symbol, _builtinStringConversion) &&
                boundArgs.All(arg => arg is not BoundSpreadExpression) &&
                !_diagnostics.All.Skip(firstCallDiagnostic).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error),
            NativeNumberOrigin = !call.IsNullConditional && call.TypeArguments.Count == 0 &&
                boundArgs.All(arg => arg is not BoundSpreadExpression) &&
                !_diagnostics.All.Skip(firstCallDiagnostic).Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                ? callee switch
                {
                    BoundVariableExpression { NativeNumberOrigin: NumberOrigin.LoadNumber } when call.Callee is IdentifierExpressionSyntax
                        => NumberOrigin.CallNumber,
                    BoundMemberAccessExpression access => access.NativeNumberOrigin,
                    _ => NumberOrigin.None
                }
                : NumberOrigin.None,
            PacksArrayFromSpread = !call.IsNullConditional
                && callee is BoundMemberAccessExpression
                {
                    IsNullConditional: false,
                    Object: BoundVariableExpression { Symbol: ClassSymbol owner },
                    Member: MethodSymbol { DeclaringClassName: "Array", Name: "from" } method
                }
                && ReferenceEquals(owner, _builtinArrayNamespace)
                && (method.RuntimeName ?? method.Name) == "from"
                && boundArgs.Any(arg => arg is BoundSpreadExpression)
        };
        if (_errorInitializerSites.TryGetValue(call, out var errorOwner) &&
            _diagnostics.All.Count == firstCallDiagnostic)
            errorOwner.BoundInitializerSite = boundCall;
        return boundCall;
    }

    // Per-call typing of the Object statics, computed after argument binding.
    private TsType ObjectStaticResultType(string name, IReadOnlyList<BoundNode> args, TsType fallback, SourceLocation at)
    {
        switch (name)
        {
            case "values" or "entries":
            {
                if (args.Count != 1)
                {
                    _diagnostics.Error($"Object.{name} expects exactly one argument", at);
                    return fallback;
                }
                if (IsNullishLiteral(args[0]))
                {
                    _diagnostics.Error($"Object.{name} cannot be called with null or undefined", at);
                    return fallback;
                }
                TsType element = ObjectValueElementType(args[0].Type);
                return name == "values"
                    ? new TsArrayType(element)
                    : new TsArrayType(new TsTupleType([TsType.String, element]));
            }
            case "hasOwn":
            {
                if (args.Count != 2)
                {
                    _diagnostics.Error("Object.hasOwn expects an object and a property key", at);
                    return fallback;
                }
                if (IsNullishLiteral(args[0]))
                    _diagnostics.Error("Object.hasOwn cannot be called with null or undefined", at);
                CheckPropertyKeyType("Object.hasOwn", args[1], at);
                return TsType.Bool;
            }
            case "fromEntries":
            {
                if (args.Count != 1)
                {
                    _diagnostics.Error("Object.fromEntries expects exactly one argument", at);
                    return fallback;
                }
                if (IsNullishLiteral(args[0]))
                {
                    _diagnostics.Error("Object.fromEntries cannot be called with null or undefined", at);
                    return fallback;
                }
                TsType valueType = args[0].Type switch
                {
                    TsArrayType { ElementType: TsTupleType { ElementTypes.Count: 2 } pair } => pair.ElementTypes[1],
                    TsMapType map => map.ValueType,
                    _ => TsType.Any,
                };
                return new TsRecordType(TsType.String, valueType);
            }
            case "assign":
            {
                if (args.Count == 0)
                {
                    _diagnostics.Error("Object.assign expects a target object", at);
                    return fallback;
                }
                if (IsNullishLiteral(args[0]) || args[0].Type is TsPrimitiveType or TsLiteralType or TsArrayType or TsTupleType)
                {
                    _diagnostics.Error("Object.assign requires an object target (arrays and primitives are not supported)", at);
                    return fallback;
                }
                return AssignResultType(args);
            }
            default:
                return fallback;
        }
    }

    private void CheckPropertyKeyType(string function, BoundNode key, SourceLocation at)
    {
        static bool Key(TsType t) => t switch
        {
            TsPrimitiveType { Name: "string" } => true,
            TsPrimitiveType { IsNumericType: true } => true,
            TsLiteralType literal => Key(literal.BaseType),
            TsUnionType union => union.Types.All(Key),
            TsAnyType or TsTypeParameter => true,
            _ => false,
        };
        if (!Key(key.Type))
            _diagnostics.Error($"{function} requires a string or number property key, got '{key.Type.Name}'", at);
    }

    // `T & U & ...` for object-like operands; the later operand wins on a clash, as at runtime.
    // Anonymous object literal types are merged into one anonymous type; anything unknown is any.
    private static TsType AssignResultType(IReadOnlyList<BoundNode> args)
    {
        var types = args.Select(arg => arg.Type).ToList();
        if (types.Any(t => t is TsAnyType or TsTypeParameter or TsNullType or TsUndefinedType or TsNullableType))
            return TsType.Any;
        if (types.All(t => t is TsClassType { Name: "Object" }))
        {
            var merged = new TsClassType("Object");
            foreach (TsClassType literal in types)
            {
                foreach (var field in literal.Fields) merged.Fields[field.Key] = field.Value;
                foreach (var property in literal.Properties) merged.Properties[property.Key] = property.Value;
            }
            return merged;
        }
        if (types.All(t => t is TsClassType or TsInterfaceType) && !HasClashingMembers(types))
            return types.Count == 1 ? types[0] : new TsIntersectionType(DistinctTypes(types));
        return TsType.Any;
    }

    private static IEnumerable<string> OwnMemberNames(TsType type) => type switch
    {
        TsClassType c => c.Fields.Keys.Concat(c.Properties.Keys).Concat(c.Methods.Keys),
        TsInterfaceType i => i.Properties.Keys.Concat(i.Methods.Keys),
        _ => [],
    };

    private static bool HasClashingMembers(IReadOnlyList<TsType> types)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in types)
            foreach (var name in OwnMemberNames(type).Distinct())
                if (!seen.Add(name)) return true;
        return false;
    }

    // A plain path, possibly wrapped in casts or non-null assertions (parentheses leave no node).
    private static bool IsSimpleReceiverPath(ExpressionSyntax expression) => expression switch
    {
        IdentifierExpressionSyntax or MemberAccessExpressionSyntax or IndexExpressionSyntax or ThisExpressionSyntax => true,
        AsExpressionSyntax cast => IsSimpleReceiverPath(cast.Expression),
        NonNullAssertionSyntax nonNull => IsSimpleReceiverPath(nonNull.Expression),
        _ => false,
    };

    // `receiver.hasOwnProperty(key)` becomes `Object.hasOwn(receiver, key)` unless the static type declares
    // a member of that name. Only plain paths are bound here so a rejected receiver can be rebound normally.
    private BoundNode? TryBindHasOwnProperty(CallExpressionSyntax call)
    {
        if (call.Callee is not MemberAccessExpressionSyntax { MemberName: "hasOwnProperty", IsNullConditional: false } member ||
            call.IsNullConditional || call.TypeArguments.Count != 0 || call.Arguments.Count != 1 ||
            call.Arguments[0] is SpreadExpressionSyntax ||
            !IsSimpleReceiverPath(member.Object))
            return null;

        int diagnostics = _diagnostics.All.Count;
        var receiver = BindExpression(member.Object);
        if (_diagnostics.All.Count != diagnostics || !CanLowerHasOwnProperty(receiver.Type))
            return null;
        var key = BindExpression(call.Arguments[0]);
        CheckPropertyKeyType("hasOwnProperty", key, call.Range.Start);
        var method = BuiltinMethod("hasOwn", TsType.Bool, "<object-keys>", member.Range);
        method.IsStatic = true;
        var callee = new BoundMemberAccessExpression(new BoundVariableExpression(_builtinObjectNamespace), method, false,
            FunctionTypeOf(method.Parameters, method.Type, method.HasDynamicSignature));
        return new BoundCallExpression(callee, [receiver, key], TsType.Bool);
    }

    private static bool CanLowerHasOwnProperty(TsType type) => type switch
    {
        TsAnyType or TsRecordType => true,
        TsClassType c => !DeclaresMember(c, "hasOwnProperty"),
        TsInterfaceType i => !i.TryFindProperty("hasOwnProperty", out _) && !i.TryFindMethod("hasOwnProperty", out _),
        _ => false,
    };

    private static bool DeclaresMember(TsClassType type, string name)
    {
        for (var current = type; current != null; current = current.BaseType)
            if (current.Fields.ContainsKey(name) || current.Properties.ContainsKey(name) || current.Methods.ContainsKey(name))
                return true;
        return false;
    }

    private static bool IsNullishLiteral(BoundNode node) =>
        node is BoundLiteralExpression { Type: TsNullType or TsUndefinedType };

    // `V` for Record<string, V>, `T` for T[], `string` for a string; any otherwise.
    private static TsType ObjectValueElementType(TsType source) => source switch
    {
        TsRecordType record => record.ValueType,
        TsArrayType array => array.ElementType,
        TsTupleType tuple => tuple.UnifiedElementType(),
        TsPrimitiveType { Name: "string" } => TsType.String,
        TsLiteralType { BaseType: TsPrimitiveType { Name: "string" } } => TsType.String,
        _ => TsType.Any,
    };

    private static bool TrySelectOverload(
        IReadOnlyList<BoundNode> args,
        IReadOnlyList<TsFunctionType> overloads,
        out TsFunctionType selected)
    {
        foreach (var overload in overloads)
        {
            var parameters = overload.Parameters.Select(ToCallParameter).ToList();
            if (IsCallCompatibleWithParameters(args, parameters))
            {
                selected = overload;
                return true;
            }
        }

        selected = null!;
        return false;
    }

    private static bool IsCallCompatibleWithParameters(
        IReadOnlyList<BoundNode> args,
        IReadOnlyList<CallParameter> expectedParams)
    {
        int restIndex = expectedParams.ToList().FindIndex(p => p.IsRest);
        int fixedCount = restIndex >= 0 ? restIndex : expectedParams.Count;
        var requiredCount = fixedCount;
        while (requiredCount > 0 && expectedParams[requiredCount - 1].IsOptional)
            requiredCount--;

        if (args.Count < requiredCount || restIndex < 0 && args.Count > expectedParams.Count)
            return false;

        for (int i = 0; i < args.Count; i++)
        {
            var parameter = i < expectedParams.Count
                ? expectedParams[i]
                : expectedParams[restIndex];
            parameter = parameter with { Type = GetCallArgumentExpectedType(parameter) };
            if (!IsArgumentAssignableToParameter(args[i].Type, parameter))
                return false;
        }

        return true;
    }

    private void ApplyExplicitGenericArguments(
        CallExpressionSyntax call,
        IReadOnlyList<TsTypeParameter> genericParameters,
        Dictionary<string, TsType> genericArguments)
    {
        if (call.TypeArguments.Count == 0)
            return;

        if (genericParameters.Count == 0)
        {
            _diagnostics.Error("Type arguments can only be used on generic functions or methods", call.Range.Start);
            return;
        }

        if (call.TypeArguments.Count != genericParameters.Count)
        {
            _diagnostics.Error(
                $"Generic call expected {genericParameters.Count} type argument(s), got {call.TypeArguments.Count}",
                call.Range.Start);
        }

        int count = Math.Min(call.TypeArguments.Count, genericParameters.Count);
        for (int i = 0; i < count; i++)
            genericArguments[genericParameters[i].Name] = ResolveType(call.TypeArguments[i]);
    }

    private List<BoundNode> BindCallArguments(
        IReadOnlyList<ExpressionSyntax> arguments,
        IReadOnlyList<CallParameter>? expectedParams,
        Dictionary<string, TsType>? genericArguments = null,
        IReadOnlyList<TsTypeParameter>? genericParameters = null,
        Func<int, TsType?>? builtinContext = null)
    {
        var result = new List<BoundNode>(arguments.Count);
        int restIndex = expectedParams?.ToList().FindIndex(p => p.IsRest) ?? -1;
        for (int i = 0; i < arguments.Count; i++)
        {
            CallParameter? expectedParam = expectedParams != null
                ? i < expectedParams.Count
                    ? expectedParams[i]
                    : restIndex >= 0
                        ? expectedParams[restIndex]
                        : null
                : null;
            var expectedType = expectedParam != null
                ? TsType.Substitute(GetCallArgumentExpectedType(expectedParam.Value), genericArguments ?? new Dictionary<string, TsType>())
                : null;

            var useConstInference = expectedParam != null &&
                genericArguments != null &&
                genericParameters != null &&
                ShouldUseConstInference(GetCallArgumentExpectedType(expectedParam.Value), genericParameters);

            if (arguments[i] is SpreadExpressionSyntax spread)
                result.Add(BindSpread(spread));
            else if (useConstInference)
                result.Add(BindExpressionForConstInference(arguments[i]));
            else if (arguments[i] is LambdaExpressionSyntax lambda && expectedType is TsFunctionType fnType)
                result.Add(BindInlineLambda(lambda, fnType));
            else if (arguments[i] is ObjectLiteralExpressionSyntax objLit &&
                     expectedType != null &&
                     !ContainsUnresolvedTypeParameter(expectedType))
                result.Add(BindExpressionWithExpectedType(objLit, expectedType));
            else if (arguments[i] is ArrayLiteralExpressionSyntax arrLit &&
                     expectedType != null &&
                     !ContainsUnresolvedTypeParameter(expectedType))
                result.Add(BindExpressionWithExpectedType(arrLit, expectedType));
            else if (expectedType != null &&
                     !ContainsUnresolvedTypeParameter(expectedType) &&
                     IsFreshLiteralContext(arguments[i]))
                result.Add(BindExpressionWithExpectedType(arguments[i], expectedType));
            else if (expectedType == null && builtinContext?.Invoke(i) is { } contextual &&
                     !ContainsUnresolvedTypeParameter(contextual) && !ContainsEnumOrSizedNumeric(contextual) &&
                     IsUnspreadFreshLiteral(arguments[i]))
                result.Add(BindExpressionWithExpectedType(arguments[i], contextual));
            else
                result.Add(BindExpression(arguments[i]));

            if (expectedParam != null && genericArguments != null)
                InferGenericArguments(GetCallArgumentExpectedType(expectedParam.Value), result[i].Type, genericArguments);
        }

        return result;
    }

    // RT-82: the builtin Array members have no declared parameter list (variadic, unchecked). A fresh literal
    // passed where the member takes an element of the receiver takes that element type as its expected type;
    // nothing else about the call is checked or changed.
    private static Func<int, TsType?>? BuiltinArrayArgumentContext(BoundNode callee)
    {
        if (callee is not BoundMemberAccessExpression
            { Member: MethodSymbol { DeclaringClassName: "Array", HasDynamicSignature: true } method } access ||
            EffectiveIndexReceiver(access.Object.Type, access.IsNullConditional) is not TsArrayType array)
            return null;
        var element = array.ElementType;
        return method.Name switch
        {
            "push" or "unshift" => _ => element,
            "includes" or "indexOf" or "lastIndexOf" or "fill" => i => i == 0 ? element : null,
            "splice" or "toSpliced" => i => i >= 2 ? element : null,
            "with" => i => i == 1 ? element : null,
            _ => null
        };
    }

    // RT-82: the untyped constructor bindings (`new Set<T>([..])`, `new Box<T>(..)` with explicit type arguments)
    // give a fresh literal argument the element or parameter type with the type arguments applied.
    private static Func<int, TsType?>? NewArgumentContext(TsType type)
    {
        if (type is TsSetType set)
            return i => i == 0 && !ContainsEnumOrSizedNumeric(set.ElementType) ? new TsArrayType(set.ElementType) : null;
        if (type is TsGenericType { Definition: TsClassType definition } generic &&
            definition.TypeParameters.Count == generic.TypeArguments.Count &&
            InheritedConstructor(definition) is { } constructor)
        {
            var map = TsType.CreateGenericMap(definition.TypeParameters, generic.TypeArguments);
            return i => i < constructor.Parameters.Count && !constructor.Parameters[i].IsRest &&
                        TsType.Substitute(constructor.Parameters[i].Type, map) is var parameterType &&
                        !ContainsEnumOrSizedNumeric(parameterType)
                ? parameterType
                : null;
        }
        return null;
    }

    private static TsType GetCallArgumentExpectedType(CallParameter parameter) =>
        parameter.IsRest && parameter.Type is TsArrayType arrayType
            ? arrayType.ElementType
            : parameter.Type;

    private static bool ContainsUnresolvedTypeParameter(TsType type) =>
        type switch
        {
            TsTypeParameter => true,
            TsArrayType array => ContainsUnresolvedTypeParameter(array.ElementType),
            TsTupleType tuple => tuple.ElementTypes.Any(ContainsUnresolvedTypeParameter),
            TsMapType map => ContainsUnresolvedTypeParameter(map.KeyType) ||
                             ContainsUnresolvedTypeParameter(map.ValueType),
            TsSetType set => ContainsUnresolvedTypeParameter(set.ElementType),
            TsNullableType nullable => ContainsUnresolvedTypeParameter(nullable.ElementType),
            TsPromiseType promise => ContainsUnresolvedTypeParameter(promise.ElementType),
            TsUnionType union => union.Types.Any(ContainsUnresolvedTypeParameter),
            TsIntersectionType intersection => intersection.Types.Any(ContainsUnresolvedTypeParameter),
            TsGenericType generic => generic.TypeArguments.Any(ContainsUnresolvedTypeParameter),
            TsFunctionType function => function.Parameters.Any(parameter => ContainsUnresolvedTypeParameter(parameter.Type)) ||
                                       ContainsUnresolvedTypeParameter(function.ReturnType),
            _ => false
        };

    private static bool ShouldUseConstInference(
        TsType type,
        IReadOnlyList<TsTypeParameter> genericParameters)
    {
        var constParameters = genericParameters
            .Where(parameter => parameter.IsConst)
            .ToDictionary(parameter => parameter.Name, StringComparer.Ordinal);
        return constParameters.Count > 0 && ShouldUseConstInference(type, constParameters);
    }

    private static bool ShouldUseConstInference(
        TsType type,
        IReadOnlyDictionary<string, TsTypeParameter> constParameters) =>
        type switch
        {
            TsTypeParameter parameter when constParameters.TryGetValue(parameter.Name, out var constParameter) =>
                constParameter.Constraint is not TsArrayType { IsReadonly: false },
            TsTypeParameter => false,
            TsArrayType array => ShouldUseConstInference(array.ElementType, constParameters),
            TsTupleType tuple => tuple.ElementTypes.Any(element => ShouldUseConstInference(element, constParameters)),
            TsMapType map => ShouldUseConstInference(map.KeyType, constParameters) ||
                             ShouldUseConstInference(map.ValueType, constParameters),
            TsSetType set => ShouldUseConstInference(set.ElementType, constParameters),
            TsNullableType nullable => ShouldUseConstInference(nullable.ElementType, constParameters),
            TsPromiseType promise => ShouldUseConstInference(promise.ElementType, constParameters),
            TsUnionType union => union.Types.Any(member => ShouldUseConstInference(member, constParameters)),
            TsIntersectionType intersection => intersection.Types.Any(member => ShouldUseConstInference(member, constParameters)),
            TsGenericType generic => generic.TypeArguments.Any(argument => ShouldUseConstInference(argument, constParameters)),
            TsFunctionType function => function.Parameters.Any(parameter => ShouldUseConstInference(parameter.Type, constParameters)) ||
                                       ShouldUseConstInference(function.ReturnType, constParameters),
            _ => false
        };

    private void ApplyInferredGenericConstraints(
        IReadOnlyList<TsTypeParameter> genericParameters,
        Dictionary<string, TsType> genericArguments,
        SourceLocation location)
    {
        foreach (var parameter in genericParameters)
        {
            if (!genericArguments.TryGetValue(parameter.Name, out var argument))
            {
                if (parameter.DefaultType != null)
                    genericArguments[parameter.Name] = parameter.DefaultType;
                continue;
            }

            if (parameter.Constraint == null || TsType.IsCompatibleWith(argument, parameter.Constraint))
                continue;

            if (parameter.IsConst)
            {
                genericArguments[parameter.Name] = parameter.Constraint;
                continue;
            }

            _diagnostics.Error(
                $"Type argument '{argument}' does not satisfy constraint '{parameter.Constraint}' for '{parameter.Name}'",
                location);
        }
    }

    private static void InferGenericArguments(
        TsType expected,
        TsType actual,
        Dictionary<string, TsType> genericArguments)
    {
        switch (expected)
        {
            case TsTypeParameter parameter:
                if (!genericArguments.ContainsKey(parameter.Name))
                    genericArguments[parameter.Name] = actual;
                return;
            case TsArrayType expectedArray when actual is TsArrayType actualArray:
                InferGenericArguments(expectedArray.ElementType, actualArray.ElementType, genericArguments);
                return;
            case TsTupleType expectedTuple when actual is TsTupleType actualTuple:
                for (int i = 0; i < expectedTuple.ElementTypes.Count && i < actualTuple.ElementTypes.Count; i++)
                    InferGenericArguments(expectedTuple.ElementTypes[i], actualTuple.ElementTypes[i], genericArguments);
                return;
            case TsTupleType expectedLiteralTuple when actual is TsArrayType literalArray:
                foreach (var element in expectedLiteralTuple.ElementTypes)
                    InferGenericArguments(element, literalArray.ElementType, genericArguments);
                return;
            case TsRecordType expectedRecord when actual is TsRecordType actualRecord:
                InferGenericArguments(expectedRecord.KeyType, actualRecord.KeyType, genericArguments);
                InferGenericArguments(expectedRecord.ValueType, actualRecord.ValueType, genericArguments);
                return;
            case TsMapType expectedMap when actual is TsMapType actualMap:
                InferGenericArguments(expectedMap.KeyType, actualMap.KeyType, genericArguments);
                InferGenericArguments(expectedMap.ValueType, actualMap.ValueType, genericArguments);
                return;
            case TsNullableType expectedNullable:
                InferGenericArguments(expectedNullable.ElementType,
                    actual is TsNullableType actualNullable ? actualNullable.ElementType : actual,
                    genericArguments);
                return;
            case TsPromiseType expectedPromise when actual is TsPromiseType actualPromise:
                InferGenericArguments(expectedPromise.ElementType, actualPromise.ElementType, genericArguments);
                return;
            case TsFunctionType expectedFunction when actual is TsFunctionType actualFunction:
                for (int i = 0; i < expectedFunction.Parameters.Count && i < actualFunction.Parameters.Count; i++)
                    InferGenericArguments(expectedFunction.Parameters[i].Type, actualFunction.Parameters[i].Type, genericArguments);
                InferGenericArguments(expectedFunction.ReturnType, actualFunction.ReturnType, genericArguments);
                return;
            case TsGenericType expectedGeneric when actual is TsGenericType actualGeneric:
                if (!expectedGeneric.Definition.Equals(actualGeneric.Definition))
                    return;
                for (int i = 0; i < expectedGeneric.TypeArguments.Count && i < actualGeneric.TypeArguments.Count; i++)
                    InferGenericArguments(expectedGeneric.TypeArguments[i], actualGeneric.TypeArguments[i], genericArguments);
                return;
        }
    }

    private void ValidateCallArguments(
        IReadOnlyList<BoundNode> args,
        IReadOnlyList<CallParameter> expectedParams,
        SourceLocation location, bool allowIgnoredTrailing = false)
    {
        int restIndex = expectedParams.ToList().FindIndex(p => p.IsRest);
        int fixedCount = restIndex >= 0 ? restIndex : expectedParams.Count;
        var requiredCount = fixedCount;
        while (requiredCount > 0 && expectedParams[requiredCount - 1].IsOptional)
            requiredCount--;

        if (args.Count < requiredCount || !allowIgnoredTrailing && restIndex < 0 && args.Count > expectedParams.Count)
        {
            _diagnostics.Error(
                restIndex >= 0
                    ? $"Expected at least {requiredCount} argument(s) but got {args.Count}"
                    : requiredCount == expectedParams.Count
                    ? $"Expected {expectedParams.Count} argument(s) but got {args.Count}"
                    : $"Expected between {requiredCount} and {expectedParams.Count} argument(s) but got {args.Count}",
                location);
            return;
        }

        for (int i = 0; i < args.Count && (i < expectedParams.Count || restIndex >= 0); i++)
        {
            var argType = args[i].Type;
            var param = i < expectedParams.Count
                ? expectedParams[i]
                : expectedParams[restIndex];
            var expectedType = GetCallArgumentExpectedType(param);
            param = param with { Type = expectedType };
            if (!IsArgumentAssignableToParameter(argType, param) && !IsToInt32Normalized(args[i], expectedType))
            {
                _diagnostics.Error(
                    $"Argument {i + 1}: cannot assign '{argType}' to parameter '{param.Name}' of type '{expectedType}'{IntegerHint(args[i], expectedType)}",
                    location);
            }
        }
    }

    private static bool IsArgumentAssignableToParameter(TsType argumentType, CallParameter parameter)
    {
        if (argumentType == TsType.Void && parameter.IsOptional)
            return true;
        // RT-40: `undefined`, `T | undefined` and `T?` stand for "not passed" on an optional or defaulted parameter.
        if (parameter.IsOptional && TryStripUndefined(argumentType, out var remainder) &&
            (remainder is null || TsType.IsCompatibleWith(remainder, parameter.Type)))
            return true;

        return TsType.IsCompatibleWith(argumentType, parameter.Type);
    }

    // True for `undefined`, `T | undefined` and `T?`; remainder is what must still be assignable
    // (null when nothing remains). Other types return false and are left to the ordinary rule.
    private static bool TryStripUndefined(TsType type, out TsType? remainder)
    {
        remainder = null;
        switch (type)
        {
            case TsUndefinedType:
                return true;
            case TsNullableType nullable:
                remainder = nullable.ElementType;
                return true;
            case TsUnionType union when union.Types.Any(t => t is TsUndefinedType):
                var rest = union.Types.Where(t => t is not TsUndefinedType).ToList();
                remainder = rest.Count == 0 ? null : rest.Count == 1 ? rest[0] : new TsUnionType(rest);
                return true;
            default:
                return false;
        }
    }

    private enum NumberConstantUse { Read, Write, Call }

    private EnumSymbol? ResolveDirectEnum(ExpressionSyntax expression) =>
        expression is IdentifierExpressionSyntax id ? _symbolTable.Lookup(id.Name) as EnumSymbol : null;

    // `m.x` for `import * as m`: resolved statically to the symbol exported as
    // `x`, which BindImport registered under the hidden name "m.x".
    private BoundNode BindNamespaceMember(ModuleSymbol ns, MemberAccessExpressionSyntax member, NumberConstantUse constantUse)
    {
        var qualified = $"{ns.Name}.{member.MemberName}";
        if (_symbolTable.Lookup(qualified) == null)
        {
            _diagnostics.Error(
                $"'{member.MemberName}' is not exported from module '{ns.FilePath}'",
                member.Range.Start, DiagnosticCode.TS2012);
            return new BoundLiteralExpression(null, TsType.Any);
        }
        if (constantUse == NumberConstantUse.Write)
        {
            _diagnostics.Error($"Cannot assign to '{member.MemberName}' because it is an import", member.Range.Start);
            return new BoundLiteralExpression(null, TsType.Any);
        }
        return BindIdentifier(new IdentifierExpressionSyntax(qualified, member.Range));
    }

    // Casts and assertions can be transparent in the bound tree. Inspect only
    // the reference itself; a key, receiver expression or other child can be
    // an independent read even when the outer operation writes.
    private bool IsDirectEnumReference(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case AsExpressionSyntax cast:
                    expression = cast.Expression;
                    continue;
                case SatisfiesExpressionSyntax assertion:
                    expression = assertion.Expression;
                    continue;
                case NonNullAssertionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case MemberAccessExpressionSyntax member:
                    return ResolveDirectEnum(member.Object) != null;
                case IndexExpressionSyntax index:
                    return ResolveDirectEnum(index.Object) != null;
                default:
                    return false;
            }
        }
    }

    private BoundNode RejectEnumReference(ExpressionSyntax expression, NumberConstantUse use)
    {
        string message = use == NumberConstantUse.Write
            ? "Cannot write to a readonly enum member"
            : "Unsupported enum value access: enum members are not callable";
        _diagnostics.Error(message, expression.Range.Start);
        return new BoundLiteralExpression(null, TsType.Any);
    }

    private BoundNode BindWriteTarget(ExpressionSyntax target) => (StaticBracket(target) ?? target) is MemberAccessExpressionSyntax member
        ? BindMemberAccess(member, constantUse: NumberConstantUse.Write)
        : IsDirectEnumReference(target)
            ? RejectEnumReference(target, NumberConstantUse.Write)
            : BindExpression(target);

    // Unlike the original root load bit, alias proof never changes how IR loads
    // the symbol. In particular a closure must still read the real capture.
    private static bool IsNativeBigIntRoot(BoundNode? receiver) =>
        receiver is BoundVariableExpression { IsNativeBigIntRoot: true } or
        BoundVariableExpression { Symbol: LocalSymbol { IsInferredNativeBigIntRoot: true } };

    private static bool IsBigIntStatic(string name) => name is "asIntN" or "asUintN";
    private static TsFunctionType BigIntStaticSignature() => new([], TsType.BigInt) { HasDynamicSignature = true };

    private static bool IsProvenNativeStringRawRoot(BoundNode? receiver) =>
        receiver is BoundVariableExpression { IsNativeStringRoot: true } or
            BoundVariableExpression { Symbol: LocalSymbol { IsInferredNativeStringRawRoot: true } };

    private static TsFunctionType NativeStringRawSignature() => new(
        [new TsParameter("template", TsType.Any) { HasDefault = true },
         new TsParameter("substitutions", new TsArrayType(TsType.Any)) { IsRest = true }],
        TsType.String);

    private BoundNode BindMemberAccess(MemberAccessExpressionSyntax member, bool allowBuiltinNumberStaticCall = false,
        NumberConstantUse constantUse = NumberConstantUse.Read, bool taggedReceiver = false,
        bool allowTextEncoderCall = false)
    {
        var bound = BindMemberAccessCore(member, allowBuiltinNumberStaticCall, constantUse, taggedReceiver, allowTextEncoderCall);
        if (bound is BoundMemberAccessExpression access) access.ContinuesChain = member.ContinuesChain;
        return bound;
    }

    // `(a?.b).c`: the parentheses end the chain, so reading through its value is checked at run time.
    private BoundNode BindReceiver(ExpressionSyntax receiver, bool consumerInChain)
    {
        var bound = BindExpression(receiver);
        if (consumerInChain || !(OptionalChain.IsRoot(receiver) && OptionalChain.HasOptionalLink(receiver)))
            return bound;
        var type = bound.Type is TsNullableType nullable ? nullable.ElementType
            : TryRemoveNullish(bound.Type, out var nonNull) ? nonNull : bound.Type;
        return new BoundCastExpression(bound, type) { RequiresNonNullish = true };
    }

    // Optional chains: a link is typed with its plain type; only the chain root adds `| undefined`.
    private static bool WrapsChainResult(ExpressionSyntax node) =>
        OptionalChain.IsRoot(node) && OptionalChain.HasOptionalLink(node);

    private BoundNode BindMemberAccessCore(MemberAccessExpressionSyntax member, bool allowBuiltinNumberStaticCall,
        NumberConstantUse constantUse, bool taggedReceiver, bool allowTextEncoderCall)
    {
        if (member.Object is IdentifierExpressionSyntax namespaceId &&
            _symbolTable.Lookup(namespaceId.Name) is ModuleSymbol namespaceSymbol)
            return BindNamespaceMember(namespaceSymbol, member, constantUse);

        if (ResolveDirectEnum(member.Object) is { } en)
        {
            if (constantUse != NumberConstantUse.Read)
                return RejectEnumReference(member, constantUse);
            if (member.IsNullConditional || !_numericEnumMembers.TryGetValue(en, out var ordinals))
                _diagnostics.Error($"Unsupported enum value access: '{en.Name}.{member.MemberName}'", member.Range.Start);
            else if (!ordinals.TryGetValue(member.MemberName, out int ordinal))
                _diagnostics.Error($"No member '{member.MemberName}' on enum '{en.Name}'", member.Range.Start);
            else
                return new BoundLiteralExpression(ordinal, TsType.Number);
            return new BoundLiteralExpression(null, TsType.Any);
        }

        var obj = BindReceiver(member.Object, member.ContinuesChain || member.IsNullConditional);
        if (ReferenceEquals(obj.Type, _nativeTextEncoder))
        {
            if (allowTextEncoderCall && member.MemberName == "encode" &&
                member.Object is NewExpressionSyntax or IdentifierExpressionSyntax && IsDirectTextEncoderReceiver(obj))
                return new BoundMemberAccessExpression(obj, _nativeTextEncode, false,
                    FunctionTypeOf(_nativeTextEncode.Parameters, _nativeTextEncode.Type));

            _diagnostics.Error("Native TextEncoder supports only a direct encode call", member.Range.Start);
            return new BoundLiteralExpression(null, TsType.Any);
        }
        if (!member.IsNullConditional && constantUse != NumberConstantUse.Write &&
            member.MemberName == "freeze" && member.Object is IdentifierExpressionSyntax &&
            obj is BoundVariableExpression frozenNamespace && IsProvenObjectNamespace(frozenNamespace.Symbol))
        {
            _diagnostics.Error("Object.freeze is not supported yet: the runtime cannot enforce immutability, " +
                "and a freeze that did not would silently mislead", member.Range.Start);
            return new BoundLiteralExpression(null, TsType.Any);
        }
        if (!member.IsNullConditional && constantUse != NumberConstantUse.Write &&
            member.MemberName is "keys" or "values" or "entries" or "assign" or "hasOwn" or "fromEntries" && member.Object is IdentifierExpressionSyntax &&
            obj is BoundVariableExpression objectNamespace && IsProvenObjectNamespace(objectNamespace.Symbol))
        {
            // No parameters in the signature: this uses the existing receiverless ABI.
            // The default result is the alias-safe one; a direct call refines it
            // from its argument (see ObjectStaticResultType).
            TsType defaultResult = member.MemberName switch
            {
                "keys" => new TsArrayType(TsType.String),
                "values" => new TsArrayType(TsType.Any),
                "assign" => TsType.Any,
                "hasOwn" => TsType.Bool,
                "fromEntries" => new TsRecordType(TsType.String, TsType.Any),
                _ => new TsArrayType(new TsTupleType([TsType.String, TsType.Any])),
            };
            var statics = BuiltinMethod(member.MemberName, defaultResult, "<object-keys>", member.Range);
            statics.IsStatic = true;
            return new BoundMemberAccessExpression(obj, statics, false,
                FunctionTypeOf(statics.Parameters, statics.Type, statics.HasDynamicSignature));
        }
        if (!member.IsNullConditional && member.Object is IdentifierExpressionSyntax &&
            _builtinDateClass != null && obj is BoundVariableExpression date &&
            ReferenceEquals(date.Symbol, _builtinDateClass))
        {
            var selector = member.MemberName switch
            {
                "now" => DateStaticSelector.Now,
                "parse" => DateStaticSelector.Parse,
                "UTC" => DateStaticSelector.Utc,
                _ => DateStaticSelector.None,
            };
            if (selector != DateStaticSelector.None)
                return new BoundMemberAccessExpression(obj, new PropertySymbol(member.MemberName,
                    new TsFunctionType([], TsType.Number) { HasDynamicSignature = true }, member.Range) { IsReadonly = true })
                { NativeDateStatic = selector };
        }
        // `of` and `from` exist only on the builtin constructor (or a chain of const aliases of it): they are not
        // members of the instance type, so instances and user subclasses keep their own member space. The runtime
        // names are not spellable by a script, so a user class named Uint8Array keeps its own statics.
        if (member.MemberName is "of" or "from" && IsBuiltinUint8ArrayConstructor(obj))
        {
            var statics = BuiltinMethod(member.MemberName, _builtinUint8ArrayClass!.ClassType, "Uint8Array", member.Range);
            statics.IsStatic = true;
            statics.RuntimeName = $"<{member.MemberName}>";
            return new BoundMemberAccessExpression(obj, statics, false,
                FunctionTypeOf(statics.Parameters, statics.Type, statics.HasDynamicSignature));
        }
        if (IsNativeBigIntRoot(obj) && IsBigIntStatic(member.MemberName))
            return new BoundMemberAccessExpression(obj,
                new PropertySymbol(member.MemberName, BigIntStaticSignature(), member.Range) { IsReadonly = true },
                member.IsNullConditional) { IsNativeBigIntStatic = true };
        bool raw = member.MemberName == "raw" && IsProvenNativeStringRawRoot(obj);
        if (raw || (obj is BoundVariableExpression { IsNativeStringRoot: true } &&
            member.MemberName is "fromCharCode" or "fromCodePoint"))
        {
            var signature = raw ? NativeStringRawSignature() : new TsFunctionType(
                [new TsParameter("values", new TsArrayType(TsType.Number)) { IsRest = true }], TsType.String);
            return new BoundMemberAccessExpression(obj,
                new PropertySymbol(member.MemberName, signature, member.Range) { IsReadonly = true },
                member.IsNullConditional)
            {
                IsNativeStringFactory = true
            };
        }

        bool originalNumberReceiver = false;
        var numberOrigin = NumberOrigin.None;

        // The default conversion is the visible Number symbol. Reuse the original
        // namespace only for this direct call, and never for a shadowing symbol.
        if (allowBuiltinNumberStaticCall && _builtinNumberNamespace is { } numberNamespace
            && _builtinNumberConversion is { } numberConversion
            && obj is BoundVariableExpression receiver && ReferenceEquals(receiver.Symbol, numberConversion))
        {
            originalNumberReceiver = member.Object is IdentifierExpressionSyntax &&
                receiver.NativeNumberOrigin == NumberOrigin.LoadNumber;
            obj = new BoundVariableExpression(numberNamespace);
        }

        // Only the original visible conversion owns these direct constant reads.
        // A user class named Number has ordinary static storage instead.
        if (!member.IsNullConditional && _builtinNumberConversion != null
            && obj is BoundVariableExpression numberValue && ReferenceEquals(numberValue.Symbol, _builtinNumberConversion)
            && StaticNumericConstants.TryGetValue(("Number", member.MemberName), out double numberConstant))
        {
            if (constantUse == NumberConstantUse.Write)
            {
                // Keep readonly member identity long enough for assignment/update diagnostics.
                var field = new FieldSymbol(member.MemberName, TsType.Number, member.Range)
                {
                    IsReadonly = true,
                    IsStatic = true
                };
                return new BoundMemberAccessExpression(obj, field);
            }
            if (constantUse == NumberConstantUse.Call)
                _diagnostics.Error($"Number constant '{member.MemberName}' is not callable", member.Range.Start);
            return new BoundLiteralExpression(numberConstant, TsType.Number);
        }

        if (obj is BoundVariableExpression { Symbol: ClassSymbol staticOwner } && staticOwner.Name != "Number" &&
            StaticNumericConstants.TryGetValue((staticOwner.Name, member.MemberName), out double constant))
        {
            return new BoundLiteralExpression(constant, TsType.Number);
        }

        Symbol? memberSym = null;
        object? managedMethod = null;
        TypedDotDeclaration? typedDot = null;
        bool nativeDateMutator = false, nativeDateLocalReader = false;

        var objType = taggedReceiver && !member.IsNullConditional &&
            obj is BoundCallExpression
            {
                IsNullConditional: false,
                Callee: BoundVariableExpression { Symbol: FunctionSymbol { TaggedReceiverType: { } resultClass } }
            } ? resultClass : obj.Type;
        if (objType is TsNullableType nullable)
            objType = nullable.ElementType;
        else if (member.IsNullConditional && TryRemoveNullish(objType, out var nonNullReceiverType))
            objType = nonNullReceiverType;
        else if (objType is TsLiteralType literalReceiver)
            objType = literalReceiver.BaseType;
        IReadOnlyDictionary<string, TsType> genericMap = new Dictionary<string, TsType>();
        if (objType is TsGenericType generic)
        {
            if (generic.Definition is TsClassType genericClass)
                genericMap = TsType.CreateGenericMap(genericClass.TypeParameters, generic.TypeArguments);
            else if (generic.Definition is TsInterfaceType genericInterface)
                genericMap = TsType.CreateGenericMap(genericInterface.TypeParameters, generic.TypeArguments);
            objType = generic.Definition;
        }

        // AG: una variable local con `ClassValue` (expresión de clase o alias
        // de clase) también accede por la puerta estática; el tipo de búsqueda
        // sigue siendo `objType` como siempre (Rev 2: sin `lookupType`).
        bool isStaticAccess = obj is BoundVariableExpression { Symbol: ClassSymbol }
            || obj is BoundVariableExpression { Symbol: LocalSymbol { ClassValue: not null } };

        if (objType is TsClassType classType)
        {
            for (var current = classType; current != null && memberSym == null; current = current.BaseType)
            {
                if (current.Fields.TryGetValue(member.MemberName, out var field) && field.IsStatic == isStaticAccess)
                {
                    if (field.IsPrivateName && _currentClassType?.Name != current.Name)
                        _diagnostics.Error($"Private field '{member.MemberName}' is not accessible here", member.Range.Start);
                    memberSym = new FieldSymbol(member.MemberName, TsType.Substitute(field.Type, genericMap), member.Range)
                    {
                        IsReadonly = field.IsReadonly,
                        IsStatic = field.IsStatic,
                        IsPrivateName = field.IsPrivateName,
                        RuntimeName = field.IsStatic
                            ? $"$static:{current.Name}:{field.Name}"
                            : field.RuntimeName ?? field.Name
                    };
                }
                else if (current.Methods.TryGetValue(member.MemberName, out var method) &&
                         (method.IsStatic == isStaticAccess || isStaticAccess && IsBuiltinStaticNamespace(current.Name)
                             && !_builtinDateMutators.Contains(method) && !_builtinDateLocalReaders.Contains(method)))
                {
                    if (method.IsPrivateName && _currentClassType?.Name != current.Name)
                        _diagnostics.Error($"Private method '{member.MemberName}' is not accessible here", member.Range.Start);
                    var methodSymbol = CreateMethodSymbol(method, current.Name, member.Range, genericMap);
                    methodSymbol.HasNoBody = current.IsSourceClass && !method.IsStatic && !method.IsPrivateName &&
                        !method.HasManagedBody && (method.IsAbstract || method.IsOptionalSignature);
                    memberSym = methodSymbol;
                    nativeDateMutator = !isStaticAccess && _builtinDateMutators.Contains(method);
                    nativeDateLocalReader = !isStaticAccess && _builtinDateLocalReaders.Contains(method);
                    if (!isStaticAccess && !member.IsNullConditional && !method.IsStatic && !method.IsPrivateName &&
                        method.HasManagedBody && method.TypeParameters.Count == 0 && current.TypeParameters.Count == 0 &&
                        genericMap.Count == 0 && ReferenceEquals(current, objType))
                    {
                        managedMethod = method.ManagedDeclaration;
                        if (FindTypedDot(current, method.Name) is { Getter: false } nomination &&
                            ReferenceEquals(nomination.Source, managedMethod))
                            typedDot = nomination;
                    }
                    if (originalNumberReceiver && ReferenceEquals(current, obj.Type))
                    {
                        if (ReferenceEquals(method, _builtinNumberParseInt))
                            numberOrigin = NumberOrigin.ParseInt;
                        else if (ReferenceEquals(method, _builtinNumberParseFloat))
                            numberOrigin = NumberOrigin.ParseFloat;
                    }
                }
                else if (current.Properties.TryGetValue(member.MemberName, out var prop) && prop.IsStatic == isStaticAccess)
                {
                    if (prop.IsPrivateName && _currentClassType?.Name != current.Name)
                        _diagnostics.Error($"Private accessor '{member.MemberName}' is not accessible here", member.Range.Start);
                    if (!isStaticAccess && !member.IsNullConditional && !prop.IsStatic && !prop.IsPrivateName &&
                        prop.HasGetter && genericMap.Count == 0 && ReferenceEquals(current, objType) &&
                        FindTypedDot(current, prop.Name) is { Getter: true } nomination)
                        typedDot = nomination;
                    memberSym = new PropertySymbol(member.MemberName, TsType.Substitute(prop.Type, genericMap), member.Range)
                    {
                        IsReadonly = prop.IsReadonly,
                        IsStatic = prop.IsStatic,
                        IsAbstract = prop.IsAbstract,
                        IsPrivateName = prop.IsPrivateName,
                        HasGetter = prop.HasGetter,
                        HasSetter = prop.HasSetter,
                        GetterName = prop.GetterName,
                        SetterName = prop.SetterName,
                        RuntimeName = prop.IsStatic ? $"$static:{current.Name}:{prop.Name}" : prop.RuntimeName,
                        DeclaringClassName = prop.DeclaringClassName ?? current.Name
                    };
                }
            }
        }
        else if (objType is TsUnionType unionType)
        {
            var memberTypes = new List<TsType>();
            var hasNullish = false;
            foreach (var candidate in unionType.Types)
            {
                if (candidate is TsNullType or TsUndefinedType)
                {
                    hasNullish = true;
                    continue;
                }

                if (!TryGetReadableMemberType(candidate, member.MemberName, out var candidateMemberType))
                {
                    memberTypes.Clear();
                    break;
                }
                memberTypes.Add(candidateMemberType);
            }

            if (memberTypes.Count > 0)
            {
                var resultMemberType = NormalizeUnion(memberTypes);
                if (hasNullish)
                    resultMemberType = new TsNullableType(resultMemberType);
                memberSym = new PropertySymbol(member.MemberName, resultMemberType, member.Range);
            }
        }
        else if (objType is TsIntersectionType intersectionType)
        {
            foreach (var candidate in intersectionType.Types)
            {
                if (TryGetReadableMemberType(candidate, member.MemberName, out var candidateMemberType))
                {
                    memberSym = new PropertySymbol(member.MemberName, candidateMemberType, member.Range);
                    break;
                }
            }
        }
        else if (objType is TsInterfaceType ifaceType)
        {
            if (ifaceType.TryFindProperty(member.MemberName, out var prop))
            {
                memberSym = new PropertySymbol(member.MemberName, TsType.Substitute(prop.Type, genericMap), member.Range)
                {
                    IsReadonly = prop.IsReadonly
                };
            }
            else if (ifaceType.TryFindMethod(member.MemberName, out var method))
            {
                memberSym = CreateMethodSymbol(method, null, member.Range, genericMap);
            }
        }
        else if (objType is TsArrayType arrayType)
        {
            memberSym = BindArrayMember(arrayType, member.MemberName, member.Range);
        }
        else if (objType is TsMapType mapType)
        {
            memberSym = BindMapMember(mapType, member.MemberName, member.Range);
        }
        else if (objType is TsSetType setType)
        {
            memberSym = BindSetMember(setType, member.MemberName, member.Range);
        }
        else if (objType is TsTupleType tupleType)
        {
            memberSym = BindArrayMember(new TsArrayType(tupleType.UnifiedElementType()), member.MemberName, member.Range);
        }
        else if (objType is TsStringBoxType or TsPrimitiveType { Name: "string" })
        {
            memberSym = BindStringMember(member.MemberName, member.Range, objType is TsStringBoxType);
        }
        else if (objType is TsRecordType memberRecord)
        {
            // RT-37: any identifier is a bag key of type V (Object.prototype names stay dynamic).
            memberSym = new PropertySymbol(member.MemberName,
                IsOrdinaryRecordKey(member.MemberName) ? memberRecord.ValueType : TsType.Any, member.Range);
        }
        else if (objType is TsAnyType or TsTypeParameter)
        {
            // Dynamic / erased-generic receivers: member exists with type any.
            memberSym = new PropertySymbol(member.MemberName, TsType.Any, member.Range);
        }

        if (memberSym == null)
        {
            _diagnostics.Error($"No member '{member.MemberName}' on type '{obj.Type}'", member.Range.Start);
            memberSym = new PropertySymbol(member.MemberName, TsType.Void, member.Range);
        }

        // Ciclo 10 (W, W-4, Rev 2 R2): el tipo base de un método referenciado
        // como valor es su tipo función; el envoltorio TsNullableType del
        // acceso ?. se aplica después, como antes.
        var baseType = memberSym is MethodSymbol methodSym
            ? FunctionTypeOf(methodSym.Parameters, methodSym.Type, methodSym.HasDynamicSignature)
            : memberSym.Type;
        var resultType = WrapsChainResult(member) && baseType is not TsNullableType
            ? new TsNullableType(baseType)
            : baseType;

        if (GetMemberAccessPath(member, allowOptional: true) is { } accessPath &&
            TryGetTemporaryMemberAccessType(accessPath, out var narrowedType))
        {
            resultType = narrowedType;
        }

        return new BoundMemberAccessExpression(obj, memberSym, member.IsNullConditional, resultType)
        {
            NativeNumberOrigin = numberOrigin,
            IsNativeDateMutator = nativeDateMutator,
            IsNativeDateLocalReader = nativeDateLocalReader,
            ManagedMethodDefinition = managedMethod,
            TypedDotDeclaration = typedDot
        };
    }

    private bool TryGetTemporaryMemberAccessType(NarrowKey accessPath, out TsType type)
    {
        // The exact path being written reads its declared type, not the narrowed one.
        if (_assignTargetKey is { } writing && writing.Equals(accessPath))
        {
            type = TsType.Void;
            return false;
        }

        foreach (var scope in _memberAccessNarrowingScopes)
        {
            // A function body never sees a member narrowing made around it: the
            // closure may run after the member changed.
            if (scope.TryGetValue(accessPath, out var narrowing) && narrowing.FunctionDepth == _functionDepth)
            {
                type = narrowing.Type;
                return true;
            }
        }

        type = TsType.Void;
        return false;
    }

    // Array/string builtin members: methods dispatch through the VM builtin
    // table under Array::/String:: names; parameter lists stay empty so the
    // binder does not enforce a fixed arity on variadic-style JS members.
    private Symbol? BindArrayMember(TsArrayType arrayType, string name, SourceRange range)
    {
        switch (name)
        {
            case "length":
                return new PropertySymbol("length", TsType.Int32, range) { IsReadonly = true };
            case "at":
            case "copyWithin":
                if (name == "copyWithin" && arrayType.IsReadonly)
                    return null;
                var relativeMethod = BuiltinMethod(name, name == "at"
                    ? new TsUnionType([arrayType.ElementType, TsType.Undefined])
                    : arrayType, "Array", range);
                // Keep native aliases separate from ordinary lexical Array methods.
                relativeMethod.RuntimeName = $"<relative-{name}>";
                return relativeMethod;
            case "push":
            case "unshift":
                if (arrayType.IsReadonly)
                    return null;
                return BuiltinMethod(name, TsType.Int32, "Array", range);
            case "pop":
            case "shift":
                if (arrayType.IsReadonly)
                    return null;
                return BuiltinMethod(name, arrayType.ElementType, "Array", range);
            case "reverse":
            case "fill":
            case "splice":
                if (arrayType.IsReadonly)
                    return null;
                return BuiltinMethod(name, arrayType, "Array", range);
            case "toReversed":
                return BuiltinMethod(name, new TsArrayType(arrayType.ElementType), "Array", range);
            case "toSorted":
            case "toSpliced":
            case "with":
                var copyMethod = BuiltinMethod(name, new TsArrayType(arrayType.ElementType), "Array", range);
                // Ordinary lexical class Array methods must keep their own qualified names.
                copyMethod.RuntimeName = $"<copy-{name}>";
                return copyMethod;
            case "slice":
            case "concat":
                return BuiltinMethod(name, arrayType, "Array", range);
            case "includes":
                return BuiltinMethod(name, TsType.Bool, "Array", range);
            case "indexOf":
            case "lastIndexOf":
                return BuiltinMethod(name, TsType.Int32, "Array", range);
            case "join":
                return BuiltinMethod(name, TsType.String, "Array", range);
            case "map":
            case "flatMap":
                return BuiltinMethod(name, new TsArrayType(TsType.Any), "Array", range);
            case "filter":
                return BuiltinMethod(name, arrayType, "Array", range);
            case "sort":
                if (arrayType.IsReadonly)
                    return null;
                return BuiltinMethod(name, arrayType, "Array", range);
            case "forEach":
                return BuiltinMethod(name, TsType.Void, "Array", range);
            case "reduce":
                return BuiltinMethod(name, TsType.Any, "Array", range);
            case "some":
            case "every":
                return BuiltinMethod(name, TsType.Bool, "Array", range);
            case "find":
            case "findLast":
                return BuiltinMethod(name, new TsNullableType(arrayType.ElementType), "Array", range);
            case "findIndex":
            case "findLastIndex":
                return BuiltinMethod(name, TsType.Int32, "Array", range);
            case "flat":
                return BuiltinMethod(name, new TsArrayType(TsType.Any), "Array", range);
            default:
                return null;
        }
    }

    private Symbol? BindStringMember(string name, SourceRange range, bool box = false)
    {
        switch (name)
        {
            case "length":
                return new PropertySymbol("length", TsType.Int32, range) { IsReadonly = box };
            case "valueOf" or "toString" when box:
                return new MethodSymbol(name, TsType.String, range) { DeclaringClassName = "String" };
            case "isWellFormed":
                return BuiltinMethod(name, TsType.Bool, "String", range);
            case "toWellFormed":
            case "charAt":
            case "toUpperCase":
            case "toLowerCase":
            case "substring":
            case "slice":
            case "trim":
            case "trimStart":
            case "trimEnd":
            case "repeat":
            case "concat":
            case "replace":
            case "replaceAll":
            case "padStart":
            case "padEnd":
                return BuiltinMethod(name, TsType.String, "String", range);
            case "charCodeAt":
                return BuiltinMethod(name, TsType.Number, "String", range);
            case "codePointAt":
                return BuiltinMethod(name, new TsUnionType([TsType.Number, TsType.Undefined]), "String", range);
            case "at":
                return BuiltinMethod(name, new TsUnionType([TsType.String, TsType.Undefined]), "String", range);
            case "indexOf":
            case "lastIndexOf":
                return BuiltinMethod(name, TsType.Int32, "String", range);
            case "includes":
            case "startsWith":
            case "endsWith":
                return BuiltinMethod(name, TsType.Bool, "String", range);
            case "split":
                return BuiltinMethod(name, new TsArrayType(TsType.String), "String", range);
            default:
                return null;
        }
    }

    private static MethodSymbol BuiltinMethod(string name, TsType returnType, string declaringClass, SourceRange range)
    {
        return new MethodSymbol(name, returnType, range)
        {
            DeclaringClassName = declaringClass,
            HasDynamicSignature = true
        };
    }

    private static MethodSymbol CreateMethodSymbol(
        TsMethod method,
        string? declaringClass,
        SourceRange range,
        IReadOnlyDictionary<string, TsType>? genericMap = null)
    {
        genericMap ??= new Dictionary<string, TsType>();
        var sym = new MethodSymbol(method.Name, TsType.Substitute(method.ReturnType, genericMap), range)
        {
            DeclaringClassName = declaringClass,
            HasManagedBody = method.HasManagedBody,
            IsAsync = method.IsAsync,
            IsStatic = method.IsStatic,
            IsAbstract = method.IsAbstract,
            IsPrivateName = method.IsPrivateName,
            HasDynamicSignature = declaringClass != null && IsBuiltinStaticNamespace(declaringClass),
            RuntimeName = method.RuntimeName
        };
        sym.TypeParameters.AddRange(method.TypeParameters.Select(CloneTypeParameter));
        foreach (var p in method.Parameters)
        {
            sym.Parameters.Add(new ParameterSymbol(p.Name, TsType.Substitute(p.Type, genericMap), range)
            {
                HasDefault = p.HasDefault,
                DefaultValue = p.DefaultValue,
                IsRest = p.IsRest
            });
        }
        return sym;
    }

    // RT-41b: `t ??= v`, `t &&= v` and `t ||= v` are lowered to `t = t op v`, which evaluates the target's
    // receiver and key twice. That is only equivalent when evaluating them has no side effects.
    private static bool IsSideEffectFreeTarget(ExpressionSyntax e) => e switch
    {
        IdentifierExpressionSyntax or LiteralExpressionSyntax or ThisExpressionSyntax => true,
        MemberAccessExpressionSyntax m => IsSideEffectFreeTarget(m.Object),
        IndexExpressionSyntax i => IsSideEffectFreeTarget(i.Object) && IsSideEffectFreeTarget(i.Index),
        NonNullAssertionSyntax n => IsSideEffectFreeTarget(n.Expression),
        BinaryExpressionSyntax b => IsSideEffectFreeTarget(b.Left) && IsSideEffectFreeTarget(b.Right),
        UnaryExpressionSyntax { OperatorToken.Kind: not (TokenKind.PlusPlus or TokenKind.MinusMinus) } u =>
            IsSideEffectFreeTarget(u.Operand),
        _ => false
    };

    private BoundNode BindAssignment(AssignmentExpressionSyntax assign)
    {
        if (assign.OperatorToken.Kind is TokenKind.QuestionQuestionEquals or TokenKind.AmpersandAmpersandEquals
                or TokenKind.PipePipeEquals && !IsSideEffectFreeTarget(assign.Target))
            _diagnostics.Error(
                $"The target of '{assign.OperatorToken.Text}' must not contain calls, '++'/'--' or assignments " +
                "(it would be evaluated twice); hoist the receiver or key into a local",
                assign.Target.Range.Start);
        if (assign.OperatorToken.Kind == TokenKind.Equals &&
            assign.Target is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax)
        {
            return BindDestructuringAssignment(assign);
        }

        var previousBindingAssignmentTarget = _bindingAssignmentTarget;
        _bindingAssignmentTarget = true;
        // The written path reads its declared type, not a narrowed one.
        var previousAssignKey = _assignTargetKey;
        _assignTargetKey = assign.Target is MemberAccessExpressionSyntax ? GetMemberAccessPath(assign.Target, allowOptional: true) : null;
        var target = BindWriteTarget(assign.Target);
        _assignTargetKey = previousAssignKey;
        _bindingAssignmentTarget = previousBindingAssignmentTarget;
        RecordInstanceofOriginWrite(target);

        MarkIndexReferenceRoot(target);
        var value = target is BoundIndexExpression or BoundMemberAccessExpression && IsRecordSlotOf(target)
            ? BindExpressionWithExpectedType(assign.Value, target.Type)
            : assign.OperatorToken.Kind is TokenKind.Equals or TokenKind.PipePipeEquals or TokenKind.AmpersandAmpersandEquals
                  or TokenKind.QuestionQuestionEquals && target.Type is not TsAnyType &&
              IsFreshLiteralContext(assign.Value)
                ? BindExpressionWithExpectedType(assign.Value, DeclaredTypeOfWriteTarget(target))
                : BindExpression(assign.Value);

        // Compound assignments (`x += y`) desugar to `x = x <op> y`.
        var compoundOp = assign.OperatorToken.Kind switch
        {
            TokenKind.PlusEquals => TokenKind.Plus,
            TokenKind.MinusEquals => TokenKind.Minus,
            TokenKind.StarEquals => TokenKind.Star,
            TokenKind.SlashEquals => TokenKind.Slash,
            TokenKind.PercentEquals => TokenKind.Percent,
            TokenKind.AmpersandEquals => TokenKind.Ampersand,
            TokenKind.PipeEquals => TokenKind.Pipe,
            TokenKind.CaretEquals => TokenKind.Caret,
            TokenKind.ShiftLeftEquals => TokenKind.ShiftLeft,
            TokenKind.ShiftRightEquals => TokenKind.ShiftRight,
            TokenKind.StarStarEquals => TokenKind.StarStar,
            TokenKind.AmpersandAmpersandEquals => TokenKind.AmpersandAmpersand,
            TokenKind.PipePipeEquals => TokenKind.PipePipe,
            TokenKind.QuestionQuestionEquals => TokenKind.QuestionQuestion,
            _ => (TokenKind?)null
        };
        var assignedValueType = value.Type; // `x ??= v` stores v only: v, not the join, must fit the target
        if (compoundOp is TokenKind op)
        {
            var resultType = InferBinaryResultType(target.Type, value.Type, op);
            if (resultType == TsType.Void && target.Type != TsType.Void && value.Type != TsType.Void)
            {
                _diagnostics.Error(
                    $"Operator '{assign.OperatorToken.Text}' cannot be applied to types '{target.Type}' and '{value.Type}'",
                    assign.OperatorToken.Location);
            }
            value = new BoundBinaryExpression(target, op, value, resultType);
        }

        if (target is BoundVariableExpression varExpr && varExpr.Symbol is LocalSymbol local && local.IsConst)
        {
            _diagnostics.Error($"Cannot assign to const variable '{local.Name}'", assign.Range.Start);
        }
        else if (target is BoundMemberAccessExpression memberExpr)
        {
            bool isReadonly = memberExpr.Member switch
            {
                FieldSymbol field => field.IsReadonly,
                PropertySymbol property => property.IsReadonly || property.HasGetter && !property.HasSetter,
                _ => false
            };
            if (isReadonly)
                _diagnostics.Error($"Cannot assign to readonly member '{memberExpr.Member.Name}'", assign.Range.Start);
        }

        var targetType = target.Type;
        // A narrowed variable accepts anything its declared type accepts.
        if (target is BoundVariableExpression { Symbol: { } writtenSymbol } &&
            _declaredOfNarrowed.TryGetValue(writtenSymbol, out var declaredOfWritten))
            targetType = declaredOfWritten;
        if (assign.OperatorToken.Kind is TokenKind.Equals or TokenKind.AmpersandAmpersandEquals or
            TokenKind.PipePipeEquals or TokenKind.QuestionQuestionEquals)
            KillWritten(assign.Target);
        var valueType = assign.OperatorToken.Kind == TokenKind.QuestionQuestionEquals ? assignedValueType : value.Type;
        if ((target is BoundVariableExpression { Symbol: LocalSymbol nativeLocal } &&
                _nativeEncoderLocals.Contains(nativeLocal) &&
                (compoundOp != null || !IsDirectTextEncoderReceiver(value))) ||
            (!TsType.IsCompatibleWith(valueType, targetType) && !IsToInt32Normalized(value, targetType)))
        {
            _diagnostics.Error(
                $"Cannot assign '{valueType}' to variable of type '{targetType}'{IntegerHint(value, targetType)}",
                assign.Range.Start);
        }

        if (target is BoundVariableExpression assignedVar && assignedVar.Symbol is LocalSymbol assignedLocal)
        {
            assignedLocal.HasKnownAssignment = true;
            // AG: la marca `ClassValue` sigue al valor asignado (misma regla
            // de tres brazos que en `BindVariableDeclaration`, incluido el alias
            // de alias); cualquier otro valor la limpia. Para asignaciones
            // compuestas `value` ya es el binario desazucarado y la marca se
            // limpia, que es lo correcto.
            if (value is BoundClassExpression assignedClassExpr)
                assignedLocal.ClassValue = assignedClassExpr.Declaration.Symbol;
            else if (value is BoundVariableExpression { Symbol: ClassSymbol assignedClassSym } &&
                !ReferenceEquals(assignedClassSym, _builtinObjectNamespace))
                assignedLocal.ClassValue = assignedClassSym;
            else if (value is BoundVariableExpression { Symbol: LocalSymbol { ClassValue: { } assignedClassValue } } &&
                !ReferenceEquals(assignedClassValue, _builtinObjectNamespace))
                assignedLocal.ClassValue = assignedClassValue;
            else
                assignedLocal.ClassValue = null;
        }

        if (compoundOp == null) value = CoerceForBigInt(value, target.Type);
        return new BoundAssignmentExpression(target, value)
        {
            IsSourceSimpleIndexWrite = assign.OperatorToken.Kind == TokenKind.Equals &&
                target is BoundIndexExpression { IsNullConditional: false }
        };
    }

    // Only the index reference itself is excluded. Its receiver and key
    // are independently evaluated values and can themselves be source reads.
    private static void MarkIndexReferenceRoot(BoundNode root)
    {
        while (root is BoundCastExpression cast)
            root = cast.Operand;
        if (root is BoundIndexExpression index)
            index.IsSourceIndexRead = false;
    }

    private BoundDestructuringAssignmentExpression BindDestructuringAssignment(AssignmentExpressionSyntax assign)
    {
        foreach (var written in PatternTargets(assign.Target))
            KillWritten(written);
        var source = BindExpression(assign.Value);
        var sourceType = source.Type;
        var sourceTemp = new LocalSymbol($"$destructure_assign_{_forOfCounter++}", source.Type, assign.Range, isConst: true);
        DefineWithDepth(sourceTemp);

        var temporaries = new List<BoundVariableDeclaration>
        {
            new(sourceTemp, source)
        };
        var assignments = new List<BoundAssignmentExpression>();
        var result = new BoundVariableExpression(sourceTemp);
        Dictionary<int, BoundIndexExpression>? selectors = IsFlatComputedRestPattern(assign.Target) ? [] : null;

        // The value of the expression stays the right-hand side; only the element reads go through the snapshot.
        var reads = result;
        if (assign.Target is ArrayLiteralExpressionSyntax && ReadsThroughIteration(sourceType))
        {
            var readTemp = new LocalSymbol($"$destructure_assign_{_forOfCounter++}", new TsArrayType(TsType.Any), assign.Range, isConst: true);
            DefineWithDepth(readTemp);
            temporaries.Add(new BoundVariableDeclaration(readTemp, new BoundIterableValuesExpression(result)));
            reads = new BoundVariableExpression(readTemp);
        }

        BindDestructuringAssignmentPattern(
            assign.Target, reads, temporaries, assignments, new List<string>(), selectors, sourceType);

        // Keep the entire legacy root for late-discovered captures. The IR
        // generator chooses the alternate only after all IsCaptured flags settle.
        if (selectors is null || temporaries.Count != 1 ||
            assignments.Any(a => a.Target is not BoundVariableExpression
                { Symbol: LocalSymbol { IsModuleScoped: false } or ParameterSymbol }))
            return new BoundDestructuringAssignmentExpression(temporaries, assignments, result);

        var steps = new List<BoundNode>();
        var exclusions = new List<BoundNode>();
        for (int i = 0; i < assignments.Count; i++)
        {
            var assignment = assignments[i];
            var property = ((ObjectLiteralExpressionSyntax)assign.Target).Properties[i];
            if (assignment.Value is BoundObjectRestExpression rest)
            {
                steps.Add(new BoundAssignmentExpression(assignment.Target,
                    BoundObjectRestExpression.WithScopedExclusions(rest.Source, rest.ExcludedKeys, exclusions.ToList())));
            }
            else if (selectors.TryGetValue(i, out var original))
            {
                var read = CaptureObjectRestKey(result, original.Index, property.Range, exclusions, steps);
                var value = assignment.Value is BoundConditionalExpression defaulted
                    ? BuildDestructuringDefault(read, defaulted.WhenTrue)
                    : read;
                steps.Add(new BoundAssignmentExpression(assignment.Target, value));
            }
            else
            {
                exclusions.Add(new BoundLiteralExpression(property.Key, TsType.String));
                steps.Add(assignment);
            }
        }
        return BoundDestructuringAssignmentExpression.WithScopedSteps(temporaries, assignments, result, steps);
    }

    private void BindDestructuringAssignmentPattern(
        ExpressionSyntax pattern,
        BoundNode source,
        List<BoundVariableDeclaration> temporaries,
        List<BoundAssignmentExpression> assignments,
        List<string> excludedObjectKeys,
        Dictionary<int, BoundIndexExpression>? selectors = null,
        TsType? sourceType = null)
    {
        switch (pattern)
        {
            case ArrayLiteralExpressionSyntax array:
                for (int i = 0; i < array.Elements.Count; i++)
                {
                    var element = array.Elements[i];
                    if (element is SpreadExpressionSyntax spread)
                    {
                        var target = BindDestructuringTarget(spread.Expression);
                        assignments.Add(new BoundAssignmentExpression(target, new BoundArraySliceExpression(source, i)));
                        continue;
                    }
                    if (element is OmittedExpressionSyntax) continue;

                    var value = new BoundIndexExpression(source, new BoundLiteralExpression(i, TsType.Int32), TsType.Any);
                    BindDestructuringAssignmentElement(element, value, temporaries, assignments, excludedObjectKeys, StaticElementType(sourceType, i));
                }
                break;

            case ObjectLiteralExpressionSyntax obj:
                var localExcludedObjectKeys = new List<string>();
                foreach (var property in obj.Properties)
                {
                    if (property is ObjectSpreadPropertySyntax spread)
                    {
                        var target = BindDestructuringTarget(spread.Value);
                        assignments.Add(new BoundAssignmentExpression(target, new BoundObjectRestExpression(source, localExcludedObjectKeys.ToList())));
                        continue;
                    }

                    if (property is ComputedObjectPropertySyntax computed)
                    {
                        var key = BindExpression(computed.KeyExpression);
                        var value = new BoundIndexExpression(source, key, TsType.Any);
                        selectors?.Add(assignments.Count, value);
                        BindDestructuringAssignmentElement(computed.Value, value, temporaries, assignments, localExcludedObjectKeys);
                    }
                    else
                    {
                        localExcludedObjectKeys.Add(property.Key);
                        var value = new BoundMemberAccessExpression(source, new PropertySymbol(property.Key, TsType.Any, property.Range));
                        BindDestructuringAssignmentElement(property.Value, value, temporaries, assignments, localExcludedObjectKeys);
                    }
                }
                break;

            default:
                assignments.Add(new BoundAssignmentExpression(BindDestructuringTarget(pattern), source));
                break;
        }
    }

    private void BindDestructuringAssignmentElement(
        ExpressionSyntax targetPattern,
        BoundNode value,
        List<BoundVariableDeclaration> temporaries,
        List<BoundAssignmentExpression> assignments,
        List<string> excludedObjectKeys,
        TsType? staticType = null)
    {
        ExpressionSyntax target = targetPattern;
        ExpressionSyntax? defaultValue = null;
        if (targetPattern is AssignmentExpressionSyntax { OperatorToken.Kind: TokenKind.Equals } defaulted)
        {
            target = defaulted.Target;
            defaultValue = defaulted.Value;
        }

        if (target is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax)
        {
            var temp = new LocalSymbol($"$destructure_nested_{_forOfCounter++}", TsType.Any, target.Range, isConst: true);
            DefineWithDepth(temp);
            var nestedValue = ApplyDestructuringDefault(value, defaultValue);
            if (target is ArrayLiteralExpressionSyntax && ReadsThroughIteration(staticType))
                nestedValue = new BoundIterableValuesExpression(nestedValue);
            temporaries.Add(new BoundVariableDeclaration(temp, nestedValue));
            BindDestructuringAssignmentPattern(target, new BoundVariableExpression(temp), temporaries, assignments, excludedObjectKeys,
                sourceType: target is ArrayLiteralExpressionSyntax ? staticType : null);
            return;
        }

        assignments.Add(new BoundAssignmentExpression(
            BindDestructuringTarget(target),
            ApplyDestructuringDefault(value, defaultValue)));
    }

    private BoundNode ApplyDestructuringDefault(BoundNode value, ExpressionSyntax? defaultValue)
    {
        if (defaultValue == null)
            return value;

        return BuildDestructuringDefault(value, BindExpression(defaultValue));
    }

    private static BoundNode BuildDestructuringDefault(BoundNode value, BoundNode fallback)
    {
        var isUndefined = new BoundBinaryExpression(value, TokenKind.TripleEquals,
            new BoundLiteralExpression(null, TsType.Undefined), TsType.Bool);
        // RT-39: like JS, the default applies to `undefined` (absent) only; an explicit `null` is kept.
        return new BoundConditionalExpression(isUndefined, fallback, value, TsType.Any);
    }

    // Scope only a fully flat object root with a simple local destination for
    // every selector and rest. Nested patterns or assignments in a selector/default
    // stay on the existing lowering until their target/hoist ordering is admitted.
    private static bool IsFlatComputedRestPattern(ExpressionSyntax pattern)
    {
        if (pattern is not ObjectLiteralExpressionSyntax obj || obj.Properties.Count < 2 ||
            obj.Properties[^1] is not ObjectSpreadPropertySyntax { Value: IdentifierExpressionSyntax } ||
            !obj.Properties.Any(p => p is ComputedObjectPropertySyntax))
            return false;

        static bool HasAssignment(SyntaxNode node) =>
            node is AssignmentExpressionSyntax || node.GetChildren().Any(HasAssignment);

        foreach (var property in obj.Properties.Take(obj.Properties.Count - 1))
        {
            if (property is ObjectSpreadPropertySyntax ||
                property is ComputedObjectPropertySyntax computed && HasAssignment(computed.KeyExpression))
                return false;
            if (property.Value is IdentifierExpressionSyntax)
                continue;
            if (property.Value is not AssignmentExpressionSyntax { Target: IdentifierExpressionSyntax,
                    OperatorToken.Kind: TokenKind.Equals } defaulted || HasAssignment(defaulted.Value))
                return false;
        }
        return true;
    }

    private static BoundNode CaptureObjectRestKey(BoundNode source, BoundNode key, SourceRange range,
        List<BoundNode> exclusions, List<BoundNode> steps)
    {
        // The unique source-root name and per-pattern ordinal distinguish captures.
        // A colon cannot appear in a source identifier, so these private names
        // cannot share the IR's name-keyed slots with script declarations.
        string prefix = ((BoundVariableExpression)source).Symbol.Name + $":rest-key:{exclusions.Count}";
        var rawSymbol = new LocalSymbol(prefix + ":raw", TsType.Any, range, isConst: true);
        var normalizedSymbol = new LocalSymbol(prefix + ":normalized", TsType.Any, range, isConst: true);
        var raw = new BoundVariableExpression(rawSymbol);
        var normalized = new BoundVariableExpression(normalizedSymbol);
        steps.Add(new BoundVariableDeclaration(rawSymbol, key));
        steps.Add(new BoundVariableDeclaration(normalizedSymbol, new BoundNormalizeObjectRestKeyExpression(source, raw)));
        exclusions.Add(normalized);
        return new BoundLoadObjectRestKeyExpression(source, raw, normalized);
    }

    private BoundNode BindDestructuringTarget(ExpressionSyntax target)
    {
        if (IsDirectEnumReference(target))
            return RejectEnumReference(target, NumberConstantUse.Write);
        var bound = BindExpression(target);
        MarkIndexReferenceRoot(bound);
        if (bound is not (BoundVariableExpression or BoundMemberAccessExpression or BoundIndexExpression))
            _diagnostics.Error("Invalid destructuring assignment target", target.Range.Start);
        RecordInstanceofOriginWrite(bound);
        if (bound is BoundVariableExpression { Symbol: LocalSymbol local } && _nativeEncoderLocals.Contains(local))
            _diagnostics.Error("Cannot destructure into an inferred native TextEncoder local", target.Range.Start);
        return bound;
    }

    private BoundNode BindBranch(ExpressionSyntax expression, TsType? expected) =>
        expected != null && IsFreshLiteralContext(expression)
            ? BindExpressionWithExpectedType(expression, expected)
            : BindExpression(expression);

    private BoundConditionalExpression BindConditional(ConditionalExpressionSyntax cond, TsType? expected = null)
    {
        var condition = BindExpression(cond.Condition);
        ValidateCondition(condition, cond.Condition.Range.Start);
        var trueNarrowings = DropNarrowingsWrittenIn(TryGetTruePathNullCheckNarrowings(cond.Condition), cond.Condition);
        var whenTrue = trueNarrowings.Count > 0
            ? BindExpressionWithTemporaryNarrowings(cond.WhenTrue, trueNarrowings, useTrueType: true, expected)
            : BindBranch(cond.WhenTrue, expected);
        var falseNarrowings = DropNarrowingsWrittenIn(TryGetFalsePathNullCheckNarrowings(cond.Condition), cond.Condition);
        var whenFalse = falseNarrowings.Count > 0
            ? BindExpressionWithTemporaryNarrowings(cond.WhenFalse, falseNarrowings, useTrueType: false, expected)
            : BindBranch(cond.WhenFalse, expected);

        TsType resultType = InferConditionalResultType(whenTrue.Type, whenFalse.Type);

        return new BoundConditionalExpression(condition, whenTrue, whenFalse, resultType);
    }

    private static TsType InferConditionalResultType(TsType whenTrue, TsType whenFalse)
    {
        if ((whenTrue is NativeTextEncoderType || whenFalse is NativeTextEncoderType) &&
            !ReferenceEquals(whenTrue, whenFalse))
            return TsType.Any;

        if (whenTrue is TsAnyType || whenFalse is TsAnyType)
            return TsType.Any;

        // `never` drops out and `unknown` absorbs, as in the union `a | b`.
        if (whenTrue is TsNeverType)
            return whenFalse;

        if (whenFalse is TsNeverType)
            return whenTrue;

        if (whenTrue is TsUnknownType || whenFalse is TsUnknownType)
            return TsType.Unknown;

        if (whenTrue is TsNullType)
            return whenFalse is TsNullableType ? whenFalse : new TsNullableType(whenFalse);

        if (whenFalse is TsNullType)
            return whenTrue is TsNullableType ? whenTrue : new TsNullableType(whenTrue);

        if (whenTrue is TsNullableType nullableTrue && whenFalse.IsAssignableTo(nullableTrue.ElementType))
            return nullableTrue;

        if (whenFalse is TsNullableType nullableFalse && whenTrue.IsAssignableTo(nullableFalse.ElementType))
            return nullableFalse;

        if (TryJoinInt64WithFloat64(WidenLiteralType(whenTrue), WidenLiteralType(whenFalse), out var joinedNumber))
            return joinedNumber;

        // `undefined` is assignable to every union, so the subtype rule below would pick it and lose the other
        // branch: with `undefined` or a union on either side the result is the reduced union of both.
        if (!whenTrue.Equals(whenFalse) &&
            (whenTrue is TsUndefinedType or TsUnionType || whenFalse is TsUndefinedType or TsUnionType))
            return ReduceLogicalUnion(new List<TsType> { whenTrue, whenFalse });

        // A type parameter that inference left unresolved is not a type to build a union from: keep the first branch.
        if (whenTrue is TsTypeParameter || whenFalse is TsTypeParameter)
            return whenTrue.IsAssignableTo(whenFalse) ? whenTrue : whenFalse.IsAssignableTo(whenTrue) ? whenFalse : whenTrue;

        // JS has one number type: two different numeric classes (`c ? 0 : n`, `c ? 0 : 1.5`) join to the wider one.
        var wideTrue = WidenLiteralType(whenTrue);
        var wideFalse = WidenLiteralType(whenFalse);
        if (IsPlainNumberClass(wideTrue) && IsPlainNumberClass(wideFalse) && !wideTrue.Equals(wideFalse))
            return WiderNumeric(wideTrue, wideFalse);

        // Same shape that differs only by numeric class inside (`number[]` and `[9]`, `{ a: number }` and `{ a: 2 }`): join inside.
        if (!wideTrue.Equals(wideFalse) && TryJoinNumericShape(whenTrue, whenFalse) is { } shapeJoin)
            return shapeJoin;

        // A branch that is a subtype of the other is absorbed by it, as in tsc's subtype reduction of the union.
        var trueIsSub = IsSubtypeWidened(whenTrue, whenFalse);
        var falseIsSub = IsSubtypeWidened(whenFalse, whenTrue);
        if (trueIsSub && falseIsSub) // the same shape: a declared type wins over the fresh literal's own type
            return whenTrue is TsClassType { Name: "Object" } && whenFalse is not TsClassType { Name: "Object" } ? whenFalse : whenTrue;
        if (trueIsSub) return whenFalse;
        if (falseIsSub) return whenTrue;
        // Unrelated branches (`c ? 1 : "a"`, `c ? n : s`) are their union, never just the first branch; branches
        // that only differ by literal-ness (`c ? 1 : 0`) keep the first one.
        if (wideTrue.Equals(wideFalse)) return whenTrue;
        return ReduceLogicalUnion(new List<TsType> { whenTrue, whenFalse });
    }

    // The join of two types of the same shape (arrays, anonymous objects) whose leaves differ only by numeric class,
    // or null when the shapes differ. An object join is one of the two branches (the one whose properties already are the join).
    private static TsType? TryJoinNumericShape(TsType left, TsType right)
    {
        var wideLeft = WidenLiteralType(left);
        var wideRight = WidenLiteralType(right);
        if (wideLeft.Equals(wideRight)) return wideLeft;
        if (IsPlainNumberClass(wideLeft) && IsPlainNumberClass(wideRight)) return WiderNumeric(wideLeft, wideRight);
        if (wideLeft is TsArrayType la && wideRight is TsArrayType ra && la.IsReadonly == ra.IsReadonly)
        {
            var element = TryJoinNumericShape(la.ElementType, ra.ElementType);
            if (element == null) return null;
            return element.Equals(la.ElementType) ? la : element.Equals(ra.ElementType) ? ra : new TsArrayType(element, la.IsReadonly);
        }

        var leftShape = ObjectShape(wideLeft);
        var rightShape = ObjectShape(wideRight);
        if (leftShape == null || rightShape == null || leftShape.Count != rightShape.Count) return null;
        var joined = new Dictionary<string, TsType>();
        foreach (var (name, type) in leftShape)
        {
            if (!rightShape.TryGetValue(name, out var other)) return null;
            var member = TryJoinNumericShape(type, other);
            if (member == null) return null;
            joined[name] = member;
        }

        if (joined.All(kv => kv.Value.Equals(leftShape[kv.Key]))) return wideLeft;
        if (joined.All(kv => kv.Value.Equals(rightShape[kv.Key]))) return wideRight;
        return null;
    }

    // `sub` is assignable to `sup` once numeric classes are widened (`{ a: int32 }` is a `{ a: number }`) and a missing
    // property of `sup` that is optional is allowed. The global assignability stays strict; this is only used to reduce
    // the two branches of a conditional.
    private static bool IsSubtypeWidened(TsType sub, TsType sup, int depth = 0)
    {
        if (sub.IsAssignableTo(sup)) return true;
        if (depth > 6) return false;
        var wideSub = WidenLiteralType(sub);
        var wideSup = WidenLiteralType(sup);
        if (IsPlainNumberClass(wideSub) && IsPlainNumberClass(wideSup)) return WiderNumeric(wideSub, wideSup).Equals(wideSup);
        if (wideSub is TsArrayType subArray && wideSup is TsArrayType supArray)
            return (!subArray.IsReadonly || supArray.IsReadonly) && IsSubtypeWidened(subArray.ElementType, supArray.ElementType, depth + 1);
        // `new Set()` / `new Map()` without type arguments are `Set<any>` / `Map<any, any>` (RT-86): tsc infers them from the
        // context, so an instance whose arguments are `any` fits the same collection of any other arguments.
        if (wideSub is TsSetType subSet && wideSup is TsSetType supSet)
            return subSet.ElementType is TsAnyType || supSet.ElementType is TsAnyType || subSet.ElementType.Equals(supSet.ElementType);
        if (wideSub is TsMapType subMap && wideSup is TsMapType supMap)
            return (subMap.KeyType is TsAnyType || supMap.KeyType is TsAnyType || subMap.KeyType.Equals(supMap.KeyType)) &&
                   (subMap.ValueType is TsAnyType || supMap.ValueType is TsAnyType || subMap.ValueType.Equals(supMap.ValueType));
        if (wideSup is TsNullableType supNullable)
            return IsSubtypeWidened(wideSub is TsNullableType subNullable ? subNullable.ElementType : wideSub, supNullable.ElementType, depth + 1);
        // Two declared classes relate by their declarations (instanceof narrowing on siblings), not by shape.
        if (wideSub is TsClassType { Name: not "Object" } && wideSup is TsClassType { Name: not "Object" }) return false;
        var supMembers = DataMembers(wideSup, out var supHasMethods);
        var subMembers = DataMembers(wideSub, out _);
        if (supMembers == null || subMembers == null) return false;
        if (supHasMethods && !MethodsCovered(wideSub, wideSup)) return false;
        foreach (var (name, supType) in supMembers)
        {
            if (!subMembers.TryGetValue(name, out var memberType))
            {
                if (supType is TsNullableType) continue;
                return false;
            }

            if (!IsSubtypeWidened(memberType, supType, depth + 1)) return false;
        }

        return true;
    }

    // Every method of `sup` (an interface or a plain class) exists in `sub` with an assignable signature.
    private static bool MethodsCovered(TsType sub, TsType sup)
    {
        IEnumerable<TsMethod> Methods(TsType t) => t switch
        {
            TsInterfaceType i => i.AllMethods(),
            TsClassType c => c.Methods.Values,
            _ => Enumerable.Empty<TsMethod>()
        };
        var subMethods = Methods(sub).GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
        return Methods(sup).All(m => subMethods.TryGetValue(m.Name, out var found) &&
            new TsFunctionType(found.Parameters, found.ReturnType).IsAssignableTo(new TsFunctionType(m.Parameters, m.ReturnType)));
    }

    // The data members of an interface, an object literal type or a plain class (public instance fields, no base
    // class, no accessors); null for anything else.
    private static Dictionary<string, TsType>? DataMembers(TsType type, out bool hasMethods)
    {
        hasMethods = false;
        switch (type)
        {
            case TsInterfaceType iface:
                hasMethods = iface.AllMethods().Any();
                return iface.AllProperties().ToDictionary(p => p.Name, p => p.Type);
            case TsClassType { BaseType: null, Properties.Count: 0, IndexSignatures.Count: 0 } cls
                when cls.Fields.Values.All(f => f.IsStatic || f.AccessModifier == TsAccessModifier.Public && !f.IsPrivateName):
                hasMethods = cls.Methods.Count > 0;
                return cls.Fields.Values.Where(f => !f.IsStatic).ToDictionary(f => f.Name, f => f.Type);
            default:
                return null;
        }
    }

    // The data properties of an anonymous object type or an object literal type; null for anything else.
    private static Dictionary<string, TsType>? ObjectShape(TsType type)
    {
        if (type is TsInterfaceType { Methods.Count: 0, ExtendedInterfaces.Count: 0 } iface && iface.Properties.Count > 0)
            return iface.Properties.ToDictionary(kv => kv.Key, kv => kv.Value.Type);
        if (type is TsClassType { Name: "Object", BaseType: null, Properties.Count: 0, Methods.Count: 0 } literal && literal.Fields.Count > 0)
            return literal.Fields.ToDictionary(kv => kv.Key, kv => kv.Value.Type);
        return null;
    }

    // JS has one number type: int64 (a number-class carrier) joined with float64 is float64,
    // so `a ?? b` and `c ? a : b` divide like JS instead of using integer division.
    private static bool TryJoinInt64WithFloat64(TsType left, TsType right, out TsType joined)
    {
        joined = left;
        if (left is TsPrimitiveType l && right is TsPrimitiveType r)
        {
            if (l.Name == "int64" && r.Name is "float64" or "number") { joined = right; return true; }
            if (r.Name == "int64" && l.Name is "float64" or "number") { joined = left; return true; }
        }

        return false;
    }

    private BoundNode BindNew(NewExpressionSyntax newExpr)
    {
        if (newExpr.Type is NamedTypeSyntax { Name: "TextEncoder", TypeArguments.Count: 0 } &&
            _symbolTable.Lookup("TextEncoder") == null && !_pendingLexicalTextEncoder &&
            !_classTypes.ContainsKey("TextEncoder") && !_interfaceTypes.ContainsKey("TextEncoder") &&
            !_typeAliases.ContainsKey("TextEncoder") && !_typeAliasDeclarations.ContainsKey("TextEncoder") &&
            LookupTypeParameter("TextEncoder") == null)
        {
            var nativeArgs = newExpr.Arguments.Select(BindExpression).ToList();
            if (nativeArgs.Count != 0)
                _diagnostics.Error("TextEncoder construction requires zero arguments", newExpr.Range.Start);
            return new BoundNewExpression(_nativeTextEncoder, nativeArgs) { IsNativeTextEncoder = true };
        }

        bool intrinsicArray = false, ordinaryClassBranch = false;
        bool nativeString = newExpr.Type is NamedTypeSyntax { Name: "String", TypeArguments.Count: 0 } &&
            _builtinStringConversion != null && ReferenceEquals(_symbolTable.Lookup("String"), _builtinStringConversion);
        var type = nativeString ? TsStringBoxType.Instance : newExpr.Type is NamedTypeSyntax named
            ? ResolveNamedType(named, out intrinsicArray, out ordinaryClassBranch)
            : ResolveType(newExpr.Type);
        if (type is TsRecordType ||
            newExpr.Type is NamedTypeSyntax { Name: "Record", TypeArguments.Count: 0 } &&
            _symbolTable.Lookup("Record") == null && FindRecordClassDeclaration() == null &&
            !_typeAliases.ContainsKey("Record") && !_typeAliasDeclarations.ContainsKey("Record") &&
            !_interfaceTypes.ContainsKey("Record") && !_enumTypes.ContainsKey("Record") &&
            LookupTypeParameter("Record") == null && !_typeValueScopes.Any(scope => scope.ContainsKey("Record")))
        {
            _diagnostics.Error("Record<K, V> is a type, not a constructor", newExpr.Range.Start);
            return new BoundLiteralExpression(null, TsType.Void);
        }
        if (!nativeString && type is TsStringBoxType && newExpr.Type is NamedTypeSyntax ordinary)
            type = new TsClassType(ordinary.Name);
        ClassSymbol? mathAllocation = null;
        if (ordinaryClassBranch && newExpr.Type is NamedTypeSyntax allocation &&
            allocation.TypeArguments.Count == 0 && !allocation.Name.Contains('.') &&
            _symbolTable.Lookup(allocation.Name) is ClassSymbol selected &&
            _mathClasses.TryGetValue(selected, out var proof) && proof.IsOrdinary &&
            string.Equals(proof.SourceName, allocation.Name, StringComparison.Ordinal) &&
            ReferenceEquals(selected.ClassType, type))
            mathAllocation = selected;
        // RT-59: literal arguments take the constructor parameter types as expected types, the same
        // way call arguments do. RT-62: a class without an own constructor takes the (forwarded)
        // parameters of its nearest ancestor constructor. Generic parameters and the Map entry
        // literal keep the untyped binding.
        var ctorParams = type is TsClassType ctorForArgs && InheritedConstructor(ctorForArgs) is { } ctorForArgsMethod
            ? ctorForArgsMethod.Parameters.Select(ToCallParameter).ToList()
            : null;
        var args = type is TsMapType && newExpr.Arguments.Count > 0 && newExpr.Arguments[0] is ArrayLiteralExpressionSyntax
            ? newExpr.Arguments.Select((argument, i) =>
                i == 0 && argument is ArrayLiteralExpressionSyntax outer
                    ? BindMapEntryLiteral(outer, (TsMapType)type)
                    : BindExpression(argument)).ToList()
            : BindCallArguments(newExpr.Arguments, ctorParams, builtinContext: ctorParams == null ? NewArgumentContext(type) : null);

        // Only Uint8Array is a real typed array. Constructing another one used to yield an empty object; the names
        // stay usable as opaque annotations, and a user declaration of any of them takes precedence.
        if (!ordinaryClassBranch && newExpr.Type is NamedTypeSyntax missing && IsUndeclaredTypedArray(missing.Name, type))
        {
            var message = $"{missing.Name} is not supported yet: Uint8Array is the only typed array";
            // An expression can be bound more than once; report each site once.
            if (!_diagnostics.All.Any(d => d.Message == message && d.Location.Equals(newExpr.Range.Start)))
                _diagnostics.Error(message, newExpr.Range.Start);
            return new BoundLiteralExpression(null, TsType.Any);
        }

        // `new Array(n)` builds a real array value, not a class instance.
        if (type is TsArrayType arrayNew)
            return new BoundArrayConstructionExpression(args, arrayNew)
            {
                PacksNativeSpread = intrinsicArray && args.Any(arg => arg is BoundSpreadExpression)
            };

        if (type is TsClassType { IsAbstract: true } abstractClass)
            _diagnostics.Error($"Cannot create an instance of abstract class '{abstractClass.Name}'", newExpr.Range.Start);

        if (type is TsClassType { Constructor: not null } ctorClass)
        {
            ValidateCallArguments(
                args,
                ctorClass.Constructor.Parameters.Select(ToCallParameter).ToList(),
                newExpr.Range.Start);
        }
        else if (type is TsClassType derivedClass && InheritedConstructor(derivedClass) is { } inheritedConstructor)
        {
            // Not yet bound constructor-less derived class: it forwards its base parameters.
            ValidateCallArguments(args, inheritedConstructor.Parameters.Select(ToCallParameter).ToList(),
                newExpr.Range.Start);
        }

        var result = new BoundNewExpression(type, args)
        {
            MathDeclaredAllocation = mathAllocation,
            TaggedDeclaredAllocation = mathAllocation,
            IsNativeStringBox = nativeString,
            IsProvenBuiltinUrlSearchParams = type is TsClassType { Name: "URLSearchParams" } &&
                newExpr.Type is NamedTypeSyntax { Name: "URLSearchParams", TypeArguments.Count: 0 } &&
                _builtinUrlSearchParamsClass != null &&
                ReferenceEquals(_symbolTable.Lookup("URLSearchParams"), _builtinUrlSearchParamsClass),
            IsProvenBuiltinDate = type is TsClassType { Name: "Date" } &&
                newExpr.Type is NamedTypeSyntax { Name: "Date", TypeArguments.Count: 0 } &&
                _builtinDateClass != null && ReferenceEquals(_symbolTable.Lookup("Date"), _builtinDateClass)
        };
        if (ErrorClassShell(type) is { } ownerType && _errorOwners.TryGetValue(ownerType, out var owner) &&
            owner.Base != null)
        {
            if (ordinaryClassBranch && newExpr.HasPlainNamedAllocation &&
                newExpr.Type is NamedTypeSyntax { TypeArguments.Count: 0 } exact &&
                exact.Name == owner.Source.Name && !ErrorLexicalShadow(exact.Name) &&
                !result.IsNativeStringBox && !result.IsProvenBuiltinDate &&
                args.All(arg => arg is not BoundSpreadExpression))
                _errorAllocations.Add((owner, exact, result, _symbolTable.Lookup(exact.Name)));
            else
                ErrorSubclass("only exact direct ordinary construction of the local class is supported", newExpr);
        }
        if (ordinaryClassBranch && type is TsClassType localType && newExpr.Type is NamedTypeSyntax nominal &&
            IsUint8LengthLocalClass(nominal, localType))
            _uint8LengthAllocations.Add((result, localType));
        return result;
    }

    private bool IsUndeclaredTypedArray(string name, TsType resolved) =>
        name is "Int8Array" or "Uint16Array" or "Int16Array" or "Uint32Array" or "Int32Array" or
            "Float16Array" or "Float32Array" or "Float64Array" or "BigInt64Array" or "BigUint64Array" &&
        resolved is TsClassType shell && shell.Name == name &&
        _symbolTable.Lookup(name) == null && !_classTypes.ContainsKey(name) && !_interfaceTypes.ContainsKey(name) &&
        !_enumTypes.ContainsKey(name) && !_typeAliases.ContainsKey(name) && !_typeAliasDeclarations.ContainsKey(name) &&
        LookupTypeParameter(name) == null && !_typeValueScopes.Any(scope => scope.ContainsKey(name));

    private BoundArrayLiteralExpression BindMapEntryLiteral(ArrayLiteralExpressionSyntax outer, TsMapType map)
    {
        var entries = new List<BoundNode>(outer.Elements.Count);
        foreach (var entry in outer.Elements)
        {
            if (entry is not ArrayLiteralExpressionSyntax pair ||
                pair.Elements.Any(element => element is SpreadExpressionSyntax))
            {
                entries.Add(BindExpression(entry));
                continue;
            }

            var elements = new List<BoundNode>(pair.Elements.Count);
            for (int i = 0; i < pair.Elements.Count; i++)
            {
                var expected = i == 0 ? map.KeyType : i == 1 ? map.ValueType : null;
                var element = expected == null
                    ? BindExpression(pair.Elements[i])
                    : BindExpressionWithExpectedType(pair.Elements[i], expected);
                if (expected != null && !TsType.IsCompatibleWith(element.Type, expected))
                    _diagnostics.Error($"Map entry position {i} has type '{element.Type}', expected '{expected}'",
                        pair.Elements[i].Range.Start);
                elements.Add(element);
            }
            entries.Add(new BoundArrayLiteralExpression(elements, new TsArrayType(TsType.Any)));
        }
        return new BoundArrayLiteralExpression(entries, new TsArrayType(TsType.Any));
    }

    private BoundThisExpression BindThis(ThisExpressionSyntax thisExpr)
    {
        var receiver = _currentReceiver ?? AbsentReceiver;
        if (_shorthandMethodReceivers.Contains(receiver))
            _diagnostics.Error(
                "'this' inside an object literal method is not supported yet; capture the object in a variable or use a function-typed property",
                thisExpr.Range.Start);
        var type = receiver.Symbol?.Type ?? new TsClassType("Unknown");
        if (_inStaticInitializer)
        {
            _diagnostics.Error("'this' cannot be used in a static field initializer", thisExpr.Range.Start);
            return new BoundThisExpression(_currentClassType ?? type) { Receiver = ForbiddenStaticReceiver };
        }
        if (receiver.Symbol is { } symbol)
            RegisterPossibleCapture(symbol);
        return new BoundThisExpression(type) { Receiver = receiver };
    }

    private BoundNode BindOmitted(OmittedExpressionSyntax omitted)
    {
        _diagnostics.Error("Array holes are only supported in destructuring patterns", omitted.Range.Start);
        return new BoundLiteralExpression(null, TsType.Any);
    }

    private BoundNode BindSuper(SuperExpressionSyntax superExpr)
    {
        // Only the two call forms that BindCallCore announced are valid; the receiver decides which
        // class `super` refers to, so a nested function, object literal or static member has none.
        bool constructorCall = ReferenceEquals(superExpr, _superConstructorCall);
        bool methodCall = ReferenceEquals(superExpr, _superMethodCall);
        TsClassType? home = methodCall && _currentReceiver != null
            ? _superHomes.GetValueOrDefault(_currentReceiver)
            : constructorCall && _inConstructor ? _currentClassType : null;
        if (home?.BaseType is not TsClassType baseClass)
        {
            _diagnostics.Error(
                ReferenceEquals(superExpr, _castSuperCall) ? "'as' and 'satisfies' cannot wrap a 'super' method; call it as 'super.method(...)' and assert the result"
                : constructorCall ? "'super' can only be used in a derived class constructor"
                : !methodCall ? "'super' can only be used as 'super(...)' or to call a method, 'super.method(...)'"
                : home == null ? "'super.method(...)' can only be used in an instance method, accessor, constructor or field initializer of a derived class"
                : $"'super.method(...)' needs a base class the compiler can name; '{home.Name}' has none",
                superExpr.Range.Start, DiagnosticCode.TS2001);
            return new BoundLiteralExpression(null, TsType.Any);
        }
        var receiver = _currentReceiver;
        if (constructorCall && _constructorSupers is { } supers && ReferenceEquals(receiver, supers.Receiver))
            supers.Calls++;
        var isLexical = receiver?.Symbol is { } symbol
            && _symbolFunctionDepth.TryGetValue(symbol, out int depth) && depth < _functionDepth;
        if (isLexical)
            RegisterPossibleCapture(receiver!.Symbol!);
        return new BoundSuperExpression(baseClass) { Receiver = receiver, IsLexicalReceiver = isLexical, Home = home };
    }

    private void AllowSuper(BoundReceiver receiver)
    {
        if (_declaredSuperHome != null)
            _superHomes[receiver] = _declaredSuperHome;
    }

    // `super.m(...)` and `super["m"](...)`, also with `!` after the member, as the member access they
    // call; null for any other callee.
    private static MemberAccessExpressionSyntax? SuperMethodCallee(CallExpressionSyntax call, ExpressionSyntax callee)
    {
        if (call is TaggedTemplateSyntax || call.IsNullConditional)
            return null;
        while (callee is NonNullAssertionSyntax assertion)
            callee = assertion.Expression;
        return callee switch
        {
            MemberAccessExpressionSyntax
            {
                IsNullConditional: false, Object: SuperExpressionSyntax { WasParenthesized: false }
            } member when !member.MemberName.StartsWith('#') => member,
            IndexExpressionSyntax
            {
                IsNullConditional: false, Object: SuperExpressionSyntax { WasParenthesized: false } receiver,
                Index: LiteralExpressionSyntax { Token: { Kind: TokenKind.StringLiteral, Value: string key } }
            } index when !key.StartsWith('#') => new MemberAccessExpressionSyntax(receiver, key, false, index.Range),
            _ => null
        };
    }

    // The `super` method callee inside an `as` or `satisfies`, which is not a supported call.
    private static MemberAccessExpressionSyntax? CastSuperCallee(CallExpressionSyntax call)
    {
        var callee = call.Callee;
        while (true)
        {
            switch (callee)
            {
                case NonNullAssertionSyntax assertion: callee = assertion.Expression; break;
                case AsExpressionSyntax cast: callee = cast.Expression; break;
                case SatisfiesExpressionSyntax check: callee = check.Expression; break;
                default: return ReferenceEquals(callee, call.Callee) ? null : SuperMethodCallee(call, callee);
            }
        }
    }

    // The nearest class from `start` that declares the instance member, and what it declares.
    private static (TsClassType Owner, TsMethod? Method, string Kind)? SuperMember(TsClassType start, string name)
    {
        var seen = new HashSet<TsClassType>(ReferenceEqualityComparer.Instance);
        for (var current = start; current != null && seen.Add(current); current = current.BaseType)
        {
            if (current.Methods.TryGetValue(name, out var method) && !method.IsStatic)
                return (current, method, "method");
            if (current.Properties.TryGetValue(name, out var property) && !property.IsStatic)
                return (current, null, "accessor");
            if (current.Fields.TryGetValue(name, out var field) && !field.IsStatic)
                return (current, null, "field");
        }
        return null;
    }

    // Only a method with a body can be called through `super`.
    private SuperCallTarget? ResolveSuperCall(BoundNode callee, MemberAccessExpressionSyntax syntax, int firstDiagnostic)
    {
        if (callee is not BoundMemberAccessExpression { Object: BoundSuperExpression super })
            return null;
        string name = syntax.MemberName;
        var found = SuperMember(super.BaseClass, name);
        string? problem = null;
        var code = DiagnosticCode.TS2001;
        if (found is not { } member)
        {
            // The member access has already reported a name that does not exist.
            if (_diagnostics.All.Skip(firstDiagnostic).Any(d => d.Severity == DiagnosticSeverity.Error))
                return null;
            problem = $"'super.{name}' is not an instance method of '{super.BaseClass.Name}'";
        }
        else if (member.Method == null)
            problem = $"'super.{name}' reaches only methods; '{name}' is {(member.Kind == "field" ? "a field" : "an accessor")} of '{member.Owner.Name}'";
        else if (member.Method.IsAbstract)
        {
            problem = $"Abstract method '{name}' in class '{member.Owner.Name}' cannot be accessed via super expression";
            code = DiagnosticCode.TS2513;
        }
        else if (member.Method.IsPrivateName || !member.Method.HasManagedBody && !member.Owner.IsBuiltinError)
            problem = $"'super.{name}' needs a method with a body; '{member.Owner.Name}.{name}' has none";
        else
        {
            super.Target = new SuperCallTarget(super.Home!, super.BaseClass, member.Owner,
                member.Method.RuntimeName ?? name, syntax.Range.Start);
            return super.Target;
        }
        _diagnostics.Error(problem, syntax.Range.Start, code);
        return null;
    }

    private BoundAwaitExpression BindAwait(AwaitExpressionSyntax awaitExpr)
    {
        var expr = TryBindImmediateNativePromiseResolve(awaitExpr.Expression) ?? BindExpression(awaitExpr.Expression);

        if (TsType.ContainsPromise(expr.Type))
            return new BoundAwaitExpression(expr, TsType.AwaitedType(expr.Type));

        _diagnostics.Warning("Awaiting non-promise type", awaitExpr.Range.Start);
        return new BoundAwaitExpression(expr, expr.Type);
    }

    private BoundNode? TryBindImmediateNativePromiseResolve(ExpressionSyntax operand)
    {
        if (operand is not CallExpressionSyntax
            {
                IsNullConditional: false, HasExplicitCallTypeArgumentList: false, TypeArguments.Count: 0,
                Callee: MemberAccessExpressionSyntax
                {
                    IsNullConditional: false, MemberName: "resolve",
                    Object: IdentifierExpressionSyntax { Name: PromiseValueName }
                }
            } call ||
            call is TaggedTemplateSyntax ||
            call.Arguments.Count > 1 || call.Arguments.Any(a => a is SpreadExpressionSyntax) ||
            _hostHasPromiseValue || _hasLexicalPromiseValue || IsPromiseValueSymbol(_symbolTable.Lookup(PromiseValueName)))
            return null;

        // Recursive argument binding has no implicit native context. Only a
        // separate, actually authored nested await can select another call.
        var args = BindCallArguments(call.Arguments, null);
        return new BoundCallExpression(new BoundVariableExpression(_immediatePromiseResolveCallee), args,
            new TsPromiseType(args.Count == 0 ? TsType.Undefined : args[0].Type))
        {
            IsImmediateNativePromiseResolve = true
        };
    }

    private BoundObjectLiteralExpression BindObjectLiteral(ObjectLiteralExpressionSyntax objLit, TsType? expectedType = null)
        => BindObjectLiteral(objLit, expectedType, constContext: false);

    private BoundObjectLiteralExpression BindObjectLiteral(
        ObjectLiteralExpressionSyntax objLit,
        TsType? expectedType,
        bool constContext)
    {
        if (expectedType is TsRecordType expectedRecord)
            return BindRecordLiteral(objLit, expectedRecord);

        var properties = new List<BoundObjectPropertyNode>();
        var structuralType = new TsClassType("Object");
        TsType resultType = structuralType;
        IReadOnlyDictionary<string, TsType> genericMap = new Dictionary<string, TsType>();
        var originalExpectedType = expectedType;
        if (expectedType is TsGenericType expectedGeneric)
        {
            if (expectedGeneric.Definition is TsInterfaceType genericInterface)
            {
                genericMap = TsType.CreateGenericMap(genericInterface.TypeParameters, expectedGeneric.TypeArguments);
                expectedType = genericInterface;
            }
            else if (expectedGeneric.Definition is TsClassType genericClass)
            {
                genericMap = TsType.CreateGenericMap(genericClass.TypeParameters, expectedGeneric.TypeArguments);
                expectedType = genericClass;
            }
        }

        if (expectedType is TsInterfaceType ifaceType)
        {
            resultType = originalExpectedType is TsGenericType ? originalExpectedType : ifaceType;
            foreach (var prop in objLit.Properties)
            {
                if (prop is ObjectSpreadPropertySyntax)
                {
                    var spreadValue = BindExpression(prop.Value);
                    properties.Add(new BoundObjectPropertyNode(string.Empty, spreadValue, spreadValue.Type, isSpread: true));
                    continue;
                }

                if (prop is ComputedObjectPropertySyntax computed)
                {
                    var key = BindExpression(computed.KeyExpression);
                    var computedValue = BindExpression(computed.Value);
                    properties.Add(new BoundObjectPropertyNode(string.Empty, computedValue, computedValue.Type, computedKey: key));
                    continue;
                }

                TsType expectedPropertyType;
                if (ifaceType.TryFindProperty(prop.Key, out var ifaceProp))
                {
                    expectedPropertyType = TsType.Substitute(ifaceProp.Type, genericMap);
                }
                else if (ifaceType.TryFindMethod(prop.Key, out var ifaceMethod))
                {
                    expectedPropertyType = new TsFunctionType(
                        ifaceMethod.Parameters
                            .Select(p => new TsParameter(p.Name, TsType.Substitute(p.Type, genericMap)))
                            .ToList(),
                        TsType.Substitute(ifaceMethod.ReturnType, genericMap));
                }
                else
                {
                    _diagnostics.Error(
                        $"Object literal property '{prop.Key}' does not exist on interface '{ifaceType.Name}'",
                        prop.Range.Start);
                    var unknownValue = BindExpression(prop.Value);
                    properties.Add(new BoundObjectPropertyNode(prop.Key, unknownValue, unknownValue.Type));
                    continue;
                }

                var value = BindExpressionWithExpectedType(prop.Value, expectedPropertyType);

                if (!TsType.IsCompatibleWith(value.Type, expectedPropertyType) && !IsToInt32Normalized(value, expectedPropertyType))
                {
                    _diagnostics.Error(
                        $"Property '{prop.Key}': cannot assign '{value.Type}' to '{expectedPropertyType}'{IntegerHint(value, expectedPropertyType)}",
                        prop.Range.Start);
                }
                properties.Add(new BoundObjectPropertyNode(prop.Key, CoerceForBigInt(value, expectedPropertyType), expectedPropertyType));
            }

            foreach (var required in ifaceType.AllProperties())
            {
                if (required.Type is TsNullableType)
                    continue;
                if (!objLit.Properties.Any(p => p.Key == required.Name))
                {
                    _diagnostics.Error(
                        $"Property '{required.Name}' is missing in object literal for interface '{ifaceType.Name}'",
                        objLit.Range.Start);
                }
            }

            foreach (var required in ifaceType.AllMethods())
            {
                if (!objLit.Properties.Any(p => p.Key == required.Name))
                {
                    _diagnostics.Error(
                        $"Method '{required.Name}' is missing in object literal for interface '{ifaceType.Name}'",
                        objLit.Range.Start);
                }
            }
        }
        else
        {
            foreach (var prop in objLit.Properties)
            {
                var value = constContext
                    ? BindExpressionForConstInference(prop.Value)
                    : BindExpression(prop.Value);
                if (prop is ObjectSpreadPropertySyntax)
                {
                    properties.Add(new BoundObjectPropertyNode(string.Empty, value, value.Type, isSpread: true));
                    AddSpreadFieldsToStructuralType(structuralType, value.Type);
                    continue;
                }

                if (prop is ComputedObjectPropertySyntax computed)
                {
                    var key = BindExpression(computed.KeyExpression);
                    properties.Add(new BoundObjectPropertyNode(string.Empty, value, value.Type, computedKey: key));
                    continue;
                }

                // RT-60: a mutable property widens a fresh literal (`{ n: 0 }.n` is `number`); `as const` keeps it.
                // A type assertion states the type, so `{ k: v as "a" | "b" }` keeps it.
                var fieldType = constContext || prop.Value is AsExpressionSyntax ? value.Type : WidenFreshPropertyType(value);
                properties.Add(new BoundObjectPropertyNode(prop.Key, value, fieldType));
                structuralType.Fields[prop.Key] = new TsField(prop.Key, fieldType)
                {
                    IsReadonly = constContext
                };
            }
        }

        return new BoundObjectLiteralExpression(properties, resultType);
    }

    // RT-37: an object literal against Record<K, V>. Every value is bound against V (so lambdas get contextual
    // parameter types), numeric/identifier/string keys are all plain bag keys, computed keys must be string/number.
    private BoundObjectLiteralExpression BindRecordLiteral(ObjectLiteralExpressionSyntax literal, TsRecordType record)
    {
        var properties = new List<BoundObjectPropertyNode>();
        var valueType = record.ValueType;
        foreach (var prop in literal.Properties)
        {
            if (prop is ObjectSpreadPropertySyntax)
            {
                var spread = BindExpression(prop.Value);
                if (spread.Type is not TsAnyType && !record.AcceptsSource(spread.Type))
                    _diagnostics.Error($"Spread of type '{spread.Type}' is not assignable to '{record.Name}'", prop.Range.Start);
                properties.Add(new BoundObjectPropertyNode(string.Empty, spread, spread.Type, isSpread: true));
                continue;
            }

            BoundNode? computedKey = null;
            if (prop is ComputedObjectPropertySyntax computed)
            {
                computedKey = BindExpression(computed.KeyExpression);
                var keyType = WidenLiteralType(computedKey.Type);
                if (keyType is not (TsAnyType or TsPrimitiveType { Name: "string" } or TsPrimitiveType { IsNumericType: true }) &&
                    keyType is not TsEnumType)
                    _diagnostics.Error($"Computed key of type '{keyType}' is not valid for '{record.Name}'", prop.Range.Start);
            }
            else if (prop.Key == "__proto__")
            {
                _diagnostics.Error($"Record key '__proto__' is not supported in '{record.Name}'", prop.Range.Start);
            }
            else if (record.KeyType is TsPrimitiveType { IsNumericType: true } &&
                     !double.TryParse(prop.Key, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                _diagnostics.Error($"Object literal property '{prop.Key}' is not a valid key for '{record.Name}'", prop.Range.Start);
            }

            var value = BindExpressionWithExpectedType(prop.Value, valueType);
            if (!TsType.IsCompatibleWith(value.Type, valueType) && !IsToInt32Normalized(value, valueType))
            {
                _diagnostics.Error(
                    $"Property '{prop.Key}': cannot assign '{value.Type}' to '{valueType}'{IntegerHint(value, valueType)}",
                    prop.Range.Start);
            }
            properties.Add(computedKey != null
                ? new BoundObjectPropertyNode(string.Empty, CoerceForBigInt(value, valueType), valueType, computedKey: computedKey)
                : new BoundObjectPropertyNode(prop.Key, CoerceForBigInt(value, valueType), valueType));
        }
        return new BoundObjectLiteralExpression(properties, record);
    }

    private static bool IsRecordKeyCompatible(TsType index, TsType key)
    {
        if (index is TsAnyType || key is TsAnyType || key is TsTypeParameter)
            return true;
        var widened = index is TsLiteralType literal ? literal.BaseType : index;
        if (key is TsPrimitiveType { Name: "string" })
            return widened is TsPrimitiveType { Name: "string" } or TsPrimitiveType { IsNumericType: true };
        return IsIndexKeyCompatible(index, key);
    }

    private static bool IsRecordSlotOf(BoundNode target) => target switch
    {
        BoundIndexExpression index => EffectiveIndexReceiver(index.Object.Type, false) is TsRecordType,
        BoundMemberAccessExpression member => EffectiveIndexReceiver(member.Object.Type, false) is TsRecordType,
        _ => false
    };

    // Ordinary object data only, not inherited or specially interpreted slots.
    private static bool IsOrdinaryRecordKey(string name) =>
        name is not ("prototype" or "constructor" or "__proto__" or "toString" or "toLocaleString" or "valueOf" or
            "hasOwnProperty" or "isPrototypeOf" or "propertyIsEnumerable" or "__defineGetter__" or "__defineSetter__" or
            "__lookupGetter__" or "__lookupSetter__");

    private static void AddSpreadFieldsToStructuralType(TsClassType target, TsType spreadType)
    {
        if (spreadType is TsClassType classType)
        {
            foreach (var field in classType.Fields.Values)
                target.Fields[field.Name] = new TsField(field.Name, field.Type)
                {
                    IsReadonly = field.IsReadonly,
                    IsStatic = field.IsStatic,
                    AccessModifier = field.AccessModifier
                };
        }
        else if (spreadType is TsInterfaceType interfaceType)
        {
            foreach (var property in interfaceType.AllProperties())
                target.Fields[property.Name] = new TsField(property.Name, property.Type)
                {
                    IsReadonly = property.IsReadonly,
                    AccessModifier = property.AccessModifier
                };
        }
    }

    // RT-82: the contexts that did not take an expected type before keep the untyped binding for a literal with a
    // spread (object or array, at any depth), which the typed binding of a literal does not accept (also for a declaration).
    private static bool IsUnspreadFreshLiteral(ExpressionSyntax expression) =>
        IsFreshLiteralContext(expression) && !ContainsSpread(expression);

    private static bool ContainsSpread(SyntaxNode node) =>
        node is ObjectSpreadPropertySyntax or SpreadExpressionSyntax || node.GetChildren().Any(ContainsSpread);

    // RT-82: the typed literal binder does not yet convert a number literal to an enum or to a sized numeric
    // (`int8`, `float32`, ...), so a context type that holds one (at any depth) keeps the untyped binding.
    private static bool ContainsEnumOrSizedNumeric(TsType type) => ContainsEnumOrSizedNumeric(type, new HashSet<TsType>());

    private static bool ContainsEnumOrSizedNumeric(TsType type, HashSet<TsType> seen)
    {
        if (!seen.Add(type)) return false;
        bool Any(IEnumerable<TsType> types) => types.Any(t => ContainsEnumOrSizedNumeric(t, seen));
        return type switch
        {
            TsEnumType => true,
            TsPrimitiveType { Name: "int8" or "uint8" or "int16" or "uint16" or "uint32" or "uint64" or "float32" or "decimal" } => true,
            TsArrayType array => ContainsEnumOrSizedNumeric(array.ElementType, seen),
            TsTupleType tuple => Any(tuple.ElementTypes),
            TsMapType map => Any(new[] { map.KeyType, map.ValueType }),
            TsRecordType record => Any(new[] { record.KeyType, record.ValueType }),
            TsSetType set => ContainsEnumOrSizedNumeric(set.ElementType, seen),
            TsNullableType nullable => ContainsEnumOrSizedNumeric(nullable.ElementType, seen),
            TsPromiseType promise => ContainsEnumOrSizedNumeric(promise.ElementType, seen),
            TsUnionType union => Any(union.Types),
            TsIntersectionType intersection => Any(intersection.Types),
            TsGenericType generic => Any(generic.TypeArguments),
            TsFunctionType function => Any(function.Parameters.Select(parameter => parameter.Type)) ||
                                       ContainsEnumOrSizedNumeric(function.ReturnType, seen),
            TsClassType @class => Any(@class.Fields.Values.Select(f => f.Type)) ||
                                  Any(@class.Properties.Values.Select(p => p.Type)),
            TsInterfaceType @interface => Any(@interface.Properties.Values.Select(p => p.Type)),
            _ => false
        };
    }

    // RT-46: the expected type reaches only fresh array/object literals (directly or through
    // `?:`, `??`, `||`, `&&`), never an existing variable, so arrays stay invariant (no int32[] -> number[]).
    private static bool IsFreshLiteralContext(ExpressionSyntax expression) => expression switch
    {
        ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax => true,
        ConditionalExpressionSyntax c => IsFreshLiteralContext(c.WhenTrue) || IsFreshLiteralContext(c.WhenFalse),
        BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.QuestionQuestion or TokenKind.PipePipe or TokenKind.AmpersandAmpersand } b =>
            IsFreshLiteralContext(b.Right),
        _ => false
    };

    private TsType DeclaredTypeOfWriteTarget(BoundNode target) =>
        target is BoundVariableExpression { Symbol: { } written } && _declaredOfNarrowed.TryGetValue(written, out var declared)
            ? declared
            : target.Type;

    // `number[] | string[]` expected for `[1, 2]`: pick the member (in union order) whose shape
    // accepts every syntactically classifiable element: an array member by element type, a tuple
    // member by equal arity and per-position fit (a spread disables the tuple pick). Otherwise
    // leave the union alone.
    private static TsType PickUnionArrayMember(ArrayLiteralExpressionSyntax array, TsUnionType union)
    {
        foreach (var member in union.Types)
        {
            if (member is TsArrayType arrayMember &&
                array.Elements.All(e => e is SpreadExpressionSyntax || ElementFitsSyntactically(e, arrayMember.ElementType)))
                return member;
            if (member is TsTupleType tuple &&
                array.Elements.Count == tuple.ElementTypes.Count &&
                array.Elements.Select((e, i) => e is not SpreadExpressionSyntax && ElementFitsSyntactically(e, tuple.ElementTypes[i])).All(fits => fits))
                return member;
        }
        return union;
    }

    // RT-59: the member of an expected union that a fresh literal is bound against. null, undefined
    // and never members are ignored; an array literal picks the member whose shape fits, an object
    // literal the one its discriminants and property names select; no unique member leaves the
    // union untouched, so the existing diagnostics are unchanged.
    private TsType PickContextualMember(ExpressionSyntax expression, TsType expected)
    {
        if (expression is not (ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax))
            return expected;
        var stripped = GetContextualObjectLiteralType(expected);
        if (stripped is not TsUnionType union)
            return stripped;
        return expression switch
        {
            ArrayLiteralExpressionSyntax array => PickUnionArrayMember(array, union),
            ObjectLiteralExpressionSyntax obj => PickUnionObjectMember(obj, union),
            _ => union
        };
    }

    // Object literal against a union of object types: the members are filtered by the literal
    // (discriminant) values of the properties given as literals, then by the property names. Only a
    // unique match is taken; otherwise the union is left alone and the diagnostics are unchanged.
    private static TsType PickUnionObjectMember(ObjectLiteralExpressionSyntax obj, TsUnionType union)
    {
        var candidates = union.Types.OfType<TsInterfaceType>().ToList();
        if (candidates.Count == 0)
            return union;
        foreach (var prop in obj.Properties)
        {
            if (prop is ObjectSpreadPropertySyntax or ComputedObjectPropertySyntax || prop.Value is not LiteralExpressionSyntax lit)
                continue;
            var narrowed = candidates.Where(c => c.TryFindProperty(prop.Key, out var p) &&
                p.Type is TsLiteralType lt && Equals(lt.Value?.ToString(), lit.Token.Value?.ToString())).ToList();
            if (narrowed.Count > 0)
                candidates = narrowed;
        }
        var keys = obj.Properties.Where(p => p is not (ObjectSpreadPropertySyntax or ComputedObjectPropertySyntax)).Select(p => p.Key).ToList();
        var byKeys = candidates.Where(c => keys.All(k => c.TryFindProperty(k, out _))).ToList();
        return byKeys.Count == 1 ? byKeys[0] : candidates.Count == 1 ? candidates[0] : union;
    }

    private static bool ElementFitsSyntactically(ExpressionSyntax element, TsType elementType)
    {
        if (elementType is TsAnyType)
            return true;
        switch (element)
        {
            case LiteralExpressionSyntax lit:
                return lit.Token.Kind switch
                {
                    TokenKind.IntegerLiteral or TokenKind.FloatLiteral => elementType.IsNumeric,
                    TokenKind.StringLiteral => elementType is TsPrimitiveType { Name: "string" },
                    TokenKind.TrueLiteral or TokenKind.FalseLiteral => elementType is TsPrimitiveType { Name: "bool" },
                    _ => false
                };
            case ArrayLiteralExpressionSyntax nested when elementType is TsArrayType inner:
                return nested.Elements.All(e => e is SpreadExpressionSyntax || ElementFitsSyntactically(e, inner.ElementType));
            default:
                return false;
        }
    }

    private BoundNode BindExpressionWithExpectedType(ExpressionSyntax expression, TsType expectedType)
    {
        expectedType = PickContextualMember(expression, expectedType);
        var unwrappedExpectedType = GetContextualObjectLiteralType(expectedType);

        return expression switch
        {
            ConditionalExpressionSyntax conditional when IsFreshLiteralContext(conditional) =>
                BindConditional(conditional, expectedType),
            BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.QuestionQuestion or TokenKind.PipePipe or TokenKind.AmpersandAmpersand } binary
                when IsFreshLiteralContext(binary.Right) => BindBinary(binary, expectedType),
            ObjectLiteralExpressionSyntax nested => BindObjectLiteral(nested, unwrappedExpectedType),
            LambdaExpressionSyntax lambda when unwrappedExpectedType is TsFunctionType fnType =>
                BindInlineLambda(lambda, fnType),
            ArrayLiteralExpressionSyntax array => BindArrayLiteral(array, unwrappedExpectedType),
            _ => BindExpression(expression)
        };
    }

    private static TsType GetContextualObjectLiteralType(TsType expectedType)
    {
        // Strips null/undefined/never and `T?` at every level (`Nullable(Union)` from an optional
        // parameter included); a union with several remaining members stays a union.
        while (true)
        {
            if (expectedType is TsNullableType nullable)
            {
                expectedType = nullable.ElementType;
                continue;
            }
            if (expectedType is not TsUnionType union)
                return expectedType;
            var nonNullish = union.Types
                .Where(type => type is not TsNullType and not TsUndefinedType and not TsNeverType)
                .ToList();
            if (nonNullish.Count == 1)
            {
                expectedType = nonNullish[0];
                continue;
            }
            return nonNullish.Count == union.Types.Count ? union : new TsUnionType(nonNullish);
        }
    }

    private BoundLambdaExpression BindInlineLambda(LambdaExpressionSyntax lambda, TsFunctionType? contextualType = null)
    {
        var name = CreateLambdaName(lambda);
        var function = BindLambdaAsFunction(name, lambda, exported: false, contextualType);

        var fnType = new TsFunctionType(
            function.Symbol.Parameters.Select(CreateTypeParameter).ToList(),
            function.Symbol.Type);
        return new BoundLambdaExpression(function, fnType);
    }

    // Local functions (anything declared outside the global scope) get a unique
    // emitted name so two functions that each declare `g` do not collide in the
    // module-wide function table. Derived from the declaration position (no
    // counter) so binding the same declaration twice yields the same name. The
    // '@' separators are not producible by ToSafeName or identifiers, which keeps
    // FunctionNames.DisplayName able to recover the source name unambiguously.
    private void AssignLocalLinkName(FunctionSymbol sym, string name, SourceRange range)
    {
        if (name.StartsWith("$lambda_", StringComparison.Ordinal)) return;
        if (_symbolTable.CurrentScope == _symbolTable.GlobalScope) return;
        sym.LinkName = $"{FunctionNames.LocalPrefix}{ToSafeName(_currentSourceFileName)}@{range.Start.Line}_{range.Start.Column}@{name}";
    }

    private string CreateLambdaName(LambdaExpressionSyntax lambda)
    {
        var source = lambda.Range.Start.Source;
        if (string.IsNullOrWhiteSpace(source))
            source = "module";

        var safeConsumer = ToSafeName(_currentSourceFileName);
        var safeSource = ToSafeName(source);
        return $"$lambda_{safeConsumer}_{safeSource}_{lambda.Range.Start.Line}_{lambda.Range.Start.Column}_{_lambdaCounter++}";
    }

    private static string ToSafeName(string value)
    {
        var fileName = Path.GetFileNameWithoutExtension(value);
        if (string.IsNullOrWhiteSpace(fileName))
            fileName = value;

        var safe = new string(fileName.Select(ch =>
            char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_').ToArray());
        return string.IsNullOrWhiteSpace(safe) ? "module" : safe;
    }

    private BoundNode BindTypeof(TypeofExpressionSyntax typeofExpr)
    {
        var operand = BindExpression(typeofExpr.Operand);

        // A positively bound local reader is a real property lookup even
        // when its declared type is callable: an own field can shadow it.
        if (operand is BoundMemberAccessExpression { IsNativeDateLocalReader: true })
            return new BoundTypeofExpression(operand);

        // Preserve the existing callable shortcut.
        if (operand.Type is TsFunctionType)
        {
            // A native Map member is an observable property read: evaluating
            // the receiver and seeing a possibly shadowed value are required.
            // Limit the exception to the actual direct member syntax and binding.
            if (typeofExpr.Operand is MemberAccessExpressionSyntax &&
                operand is BoundMemberAccessExpression
                {
                    Member: MethodSymbol { DeclaringClassName: "Map", IsStatic: false } member
                } access &&
                EffectiveIndexReceiver(access.Object.Type, access.IsNullConditional) is TsMapType &&
                member.Name is "set" or "get" or "has" or "delete" or "clear" or "keys" or "values" or "entries" or "forEach")
                return new BoundTypeofExpression(operand);
            return new BoundLiteralExpression("function", TsType.String);
        }

        // Known primitive tags still require evaluation of the operand.
        string? known = operand.Type switch
        {
            TsPrimitiveType { Name: "bigint" } => "bigint",
            TsPrimitiveType { IsNumericType: true } => "number",
            TsPrimitiveType { Name: "string" } => "string",
            TsPrimitiveType { Name: "bool" } => "boolean",
            _ => null
        };
        return known is null
            ? new BoundTypeofExpression(operand)
            : new BoundTypeofExpression(operand, known);
    }

    private BoundNode BindVoid(VoidExpressionSyntax voidExpr)
    {
        var operand = BindExpression(voidExpr.Operand);
        return new BoundVoidExpression(operand);
    }

    private BoundNode BindDelete(DeleteExpressionSyntax deleteExpr)
    {
        KillWritten(deleteExpr.Operand);
        if (IsDirectEnumReference(deleteExpr.Operand))
            return RejectEnumReference(deleteExpr.Operand, NumberConstantUse.Write);
        switch (deleteExpr.Operand)
        {
            case MemberAccessExpressionSyntax memberAccess:
            {
                var obj = BindExpression(memberAccess.Object);
                return new BoundDeleteFieldExpression(obj, memberAccess.MemberName, memberAccess.IsNullConditional)
                {
                    AllowOrdinaryOwnDelete = true,
                    ContinuesChain = memberAccess.ContinuesChain
                };
            }
            case IndexExpressionSyntax indexExpr:
            {
                var obj = BindExpression(indexExpr.Object);
                var index = BindExpression(indexExpr.Index);
                return new BoundDeleteIndexExpression(obj, index, indexExpr.IsNullConditional)
                {
                    IsMapStorage = EffectiveIndexReceiver(obj.Type, indexExpr.IsNullConditional) is TsMapType,
                    AllowOrdinaryOwnDelete = true,
                    ContinuesChain = indexExpr.ContinuesChain
                };
            }
            default:
            {
                // Evaluate operand for side effects, result discarded.
                // `delete <non-target>` is a no-op returning false.
                var operand = BindExpression(deleteExpr.Operand);
                MarkIndexReferenceRoot(operand);
                return new BoundDeleteNonReferenceExpression(operand);
            }
        }
    }

    private BoundNode BindNonNullAssertion(NonNullAssertionSyntax nonNull)
    {
        var operand = BindExpression(nonNull.Expression);
        var bound = NonNullOf(operand);
        if (bound is BoundCastExpression cast && !ReferenceEquals(cast, operand)) cast.ContinuesChain = nonNull.ContinuesChain;
        return bound;
    }

    private static BoundNode NonNullOf(BoundNode operand)
    {
        return operand.Type switch
        {
            TsNullableType nullable => new BoundCastExpression(operand, nullable.ElementType),
            TsUnionType union when union.Types.Any(t => t is TsNullType or TsNullableType) =>
                new BoundCastExpression(operand,
                    union.Types.FirstOrDefault(t => t is not TsNullType and not TsNullableType) ?? TsType.Any),
            _ => operand
        };
    }

    private BoundNode BindAsExpression(AsExpressionSyntax asExpr)
    {
        if (asExpr.TargetType is NamedTypeSyntax { Name: "const" })
        {
            // RT-60: `as const` is the one place object-literal properties keep their literal types, also
            // for objects inside an array literal (`[{ k: "a" }] as const`).
            return BindExpressionForConstInference(asExpr.Expression);
        }
        var operand = BindExpression(asExpr.Expression);
        var targetType = ResolveType(asExpr.TargetType);
        if (operand.Type.Equals(targetType)) return operand;
        var src = operand.Type is TsLiteralType lit0 ? lit0.BaseType : operand.Type;
        bool floatingSource = src is TsPrimitiveType { Name: "number" or "float64" or "float32" };
        bool intTarget = targetType == TsType.Int32 || targetType == TsType.Int64;
        return new BoundCastExpression(operand, targetType) { TruncatesToInteger = floatingSource && intTarget };
    }

    // RT-82: an array literal checked with `satisfies` against a tuple-shaped type (a tuple, or arrays of tuples) takes
    // that type as its expected type, like a declaration. `as` keeps the untyped operand: it is a comparability check.
    private BoundNode BindTupleShapedOperand(ExpressionSyntax operand, TsType targetType) =>
        operand is ArrayLiteralExpressionSyntax && IsTupleShaped(GetContextualObjectLiteralType(targetType))
            ? BindExpressionWithExpectedType(operand, targetType)
            : BindExpression(operand);

    private static bool IsTupleShaped(TsType type) =>
        type is TsTupleType || type is TsArrayType array && IsTupleShaped(array.ElementType);

    private BoundNode BindSatisfiesExpression(SatisfiesExpressionSyntax satisfiesExpr)
    {
        var targetType = ResolveType(satisfiesExpr.TargetType);
        var operand = BindTupleShapedOperand(satisfiesExpr.Expression, targetType);
        if (!TsType.IsCompatibleWith(operand.Type, targetType))
        {
            _diagnostics.Error(
                $"Type '{operand.Type}' does not satisfy '{targetType}'",
                satisfiesExpr.Range.Start);
        }

        // `satisfies` is a static check only: unlike `as`, it preserves the
        // original expression type and emits no runtime conversion.
        return operand;
    }

    // RT-52: annotations such as `Generator<number>` / `Iterable<number>` resolve to opaque named class/interface
    // types, not to any; a value of such a type can be a generator. Typed arrays (also class types) do not qualify.
    private static bool IsGeneratorLikeType(TsType type) =>
        type is TsClassType or TsInterfaceType && type.Name is "Generator" or "Iterable" or "IterableIterator" or "Iterator";

    private BoundNode BindForOf(ForOfStatementSyntax forOf)
    {
        // Desugars to an index-based loop over a VM-materialized iterable.
        // Spread, Array.from and for...of share the same runtime iterable policy.
        KillWrittenIn(forOf.Body);
        BoundNode iterable;
        using (new PromiseValueMask(this, forOf.VariableName == PromiseValueName))
            iterable = BindExpression(forOf.Iterable);
        TsType elementType = iterable.Type switch
        {
            TsArrayType arr => arr.ElementType,
            TsPrimitiveType { Name: "string" } => TsType.String,
            _ => TsType.Any
        };
        if (elementType is TsAnyType && iterable.Type is not (TsAnyType or TsArrayType or TsClassType or TsInterfaceType or TsMapType or TsSetType))
        {
            _diagnostics.Error($"for...of requires an iterable value, got '{iterable.Type}'",
                forOf.Iterable.Range.Start);
        }

        _symbolTable.PushScope();
        using var promiseMask = new PromiseValueMask(this,
            forOf.VariableName == PromiseValueName || OwnsPromiseValue(forOf.Body));
        int id = _forOfCounter++;

        // RT-52: an `any` source may be a generator (generator calls are typed any). Iterate it lazily with the
        // next()/return() protocol: it = open(src); try { while (step(it)) { x = value(it); body } } finally { close(it) }.
        // Arrays, strings, Map, Set, typed arrays and other statically typed sources keep the snapshot lowering below.
        if (iterable.Type is TsAnyType || IsGeneratorLikeType(iterable.Type))
        {
            var itSym = new LocalSymbol($"$of_it_{id}", TsType.Any, forOf.Range, isConst: true);
            DefineWithDepth(itSym);
            BoundNode ItRef() => new BoundVariableExpression(itSym);
            var itDecl = new BoundVariableDeclaration(itSym, new BoundIterOpExpression(0, iterable, TsType.Any));
            var lazyElement = new LocalSymbol(forOf.VariableName, TsType.Any, forOf.Range, forOf.IsConst);
            DefineWithDepth(lazyElement);
            var lazyElementDecl = new BoundVariableDeclaration(lazyElement, new BoundIterOpExpression(2, ItRef(), TsType.Any));
            _loopDepth++;
            _breakableDepth++;
            BoundNode lazyBody;
            try { lazyBody = BindStatement(forOf.Body); }
            finally { _loopDepth--; _breakableDepth--; }
            var lazyLoop = new BoundForStatement(null, new BoundIterOpExpression(1, ItRef(), TsType.Bool), null,
                new BoundBlockStatement(new List<BoundNode> { lazyElementDecl, lazyBody }));
            var guarded = new BoundTryStatement(new BoundBlockStatement(new List<BoundNode> { lazyLoop }), null, null,
                new BoundBlockStatement(new List<BoundNode>
                {
                    new BoundExpressionStatement(new BoundIterOpExpression(3, ItRef(), TsType.Void))
                }));
            _symbolTable.PopScope();
            return new BoundBlockStatement(new List<BoundNode> { itDecl, guarded }) { IsLoopWrapper = true };
        }

        var arrSym = new LocalSymbol($"$of_arr_{id}", new TsArrayType(elementType), forOf.Range, isConst: true);
        var idxSym = new LocalSymbol($"$of_idx_{id}", TsType.Int32, forOf.Range);
        DefineWithDepth(arrSym);
        DefineWithDepth(idxSym);

        var arrDecl = new BoundVariableDeclaration(arrSym, new BoundIterableValuesExpression(iterable));
        var idxDecl = new BoundVariableDeclaration(idxSym, new BoundLiteralExpression(0, TsType.Int32));

        var lengthAccess = new BoundMemberAccessExpression(
            new BoundVariableExpression(arrSym),
            new PropertySymbol("length", TsType.Int32, forOf.Range));
        var condition = new BoundBinaryExpression(
            new BoundVariableExpression(idxSym), TokenKind.LessThan, lengthAccess, TsType.Bool);
        var increment = new BoundAssignmentExpression(
            new BoundVariableExpression(idxSym),
            new BoundBinaryExpression(
                new BoundVariableExpression(idxSym), TokenKind.Plus,
                new BoundLiteralExpression(1, TsType.Int32), TsType.Int32));

        var elementSym = new LocalSymbol(forOf.VariableName, elementType, forOf.Range, forOf.IsConst);
        DefineWithDepth(elementSym);
        var elementDecl = new BoundVariableDeclaration(elementSym,
            new BoundIndexExpression(
                new BoundVariableExpression(arrSym),
                new BoundVariableExpression(idxSym),
                elementType));

        _loopDepth++;
        _breakableDepth++;
        BoundNode body;
        try
        {
            body = BindStatement(forOf.Body);
        }
        finally
        {
            _loopDepth--;
            _breakableDepth--;
        }
        var loopBody = new BoundBlockStatement(new List<BoundNode> { elementDecl, body });
        var initializer = new BoundBlockStatement(new List<BoundNode> { arrDecl, idxDecl });
        var loop = new BoundForStatement(initializer, condition, increment, loopBody);

        _symbolTable.PopScope();
        return loop;
    }

    private BoundRegexLiteralExpression BindRegexLiteral(RegexLiteralExpressionSyntax regex)
    {
        return new BoundRegexLiteralExpression(regex.Pattern, regex.Flags);
    }

    private BoundSpreadExpression BindSpread(SpreadExpressionSyntax spread)
    {
        var expression = BindExpression(spread.Expression);
        return new BoundSpreadExpression(expression);
    }

    private BoundNode BindForIn(ForInStatementSyntax forIn)
    {
        // Snapshot keys exactly once before the loop. This makes mutation during
        // iteration deterministic and prevents the body from observing host members.
        KillWrittenIn(forIn.Body);
        BoundNode enumerable;
        using (new PromiseValueMask(this, forIn.VariableName == PromiseValueName))
            enumerable = BindExpression(forIn.Enumerable);
        bool supported = enumerable.Type is TsAnyType or TsArrayType or TsClassType or TsInterfaceType or TsRecordType ||
                         enumerable.Type == TsType.String;
        if (!supported)
        {
            _diagnostics.Error($"for...in requires an object, array, string, or any, got '{enumerable.Type}'",
                forIn.Enumerable.Range.Start);
        }

        _symbolTable.PushScope();
        using var promiseMask = new PromiseValueMask(this,
            forIn.VariableName == PromiseValueName || OwnsPromiseValue(forIn.Body));
        int id = _forOfCounter++;
        var keysType = new TsArrayType(TsType.String);
        var keysSym = new LocalSymbol($"$in_keys_{id}", keysType, forIn.Range, isConst: true);
        var idxSym = new LocalSymbol($"$in_idx_{id}", TsType.Int32, forIn.Range);
        DefineWithDepth(keysSym);
        DefineWithDepth(idxSym);

        var keysDecl = new BoundVariableDeclaration(keysSym, new BoundEnumerateKeysExpression(enumerable));
        var idxDecl = new BoundVariableDeclaration(idxSym, new BoundLiteralExpression(0, TsType.Int32));
        var condition = new BoundBinaryExpression(
            new BoundVariableExpression(idxSym), TokenKind.LessThan,
            new BoundMemberAccessExpression(new BoundVariableExpression(keysSym),
                new PropertySymbol("length", TsType.Int32, forIn.Range)), TsType.Bool);
        var increment = new BoundAssignmentExpression(new BoundVariableExpression(idxSym),
            new BoundBinaryExpression(new BoundVariableExpression(idxSym), TokenKind.Plus,
                new BoundLiteralExpression(1, TsType.Int32), TsType.Int32));
        var keySym = new LocalSymbol(forIn.VariableName, TsType.String, forIn.Range, forIn.IsConst);
        DefineWithDepth(keySym);
        var keyDecl = new BoundVariableDeclaration(keySym,
            new BoundIndexExpression(new BoundVariableExpression(keysSym), new BoundVariableExpression(idxSym), TsType.String));

        _loopDepth++;
        _breakableDepth++;
        BoundNode body;
        try { body = BindStatement(forIn.Body); }
        finally { _loopDepth--; _breakableDepth--; }

        _symbolTable.PopScope();
        var initializer = new BoundBlockStatement(new List<BoundNode> { keysDecl, idxDecl });
        return new BoundForStatement(initializer, condition, increment,
            new BoundBlockStatement(new List<BoundNode> { keyDecl, body }));
    }

    private BoundNode BindExpressionForConstInference(ExpressionSyntax expression) =>
        expression switch
        {
            ObjectLiteralExpressionSyntax objLit => BindObjectLiteral(objLit, expectedType: null, constContext: true),
            ArrayLiteralExpressionSyntax arrLit => BindArrayLiteral(arrLit, expectedType: null, constContext: true),
            _ => BindExpression(expression)
        };

    private BoundArrayLiteralExpression BindArrayLiteral(ArrayLiteralExpressionSyntax arrLit, TsType? expectedType = null)
        => BindArrayLiteral(arrLit, expectedType, constContext: false);

    private BoundArrayLiteralExpression BindArrayLiteral(
        ArrayLiteralExpressionSyntax arrLit,
        TsType? expectedType,
        bool constContext,
        bool legacyWholeTupleContext = false)
    {
        if (expectedType is TsTupleType tuple)
        {
            if (!legacyWholeTupleContext && !arrLit.Elements.Any(e => e is SpreadExpressionSyntax))
                return BindContextualTupleLiteral(arrLit, tuple);

            // Preserve the old whole-tuple context on consecutive direct array-literal
            // edges only. Ordinary array elements and genuine tuple slots dispatch normally.
            legacyWholeTupleContext = true;
        }

        var expectedElementType = expectedType switch
        {
            TsNullableType nullable => nullable.ElementType,
            TsArrayType array => array.ElementType,
            _ => expectedType
        };

        var elements = new List<BoundNode>(arrLit.Elements.Count);
        for (int i = 0; i < arrLit.Elements.Count; i++)
        {
            if (arrLit.Elements[i] is SpreadExpressionSyntax spread)
                elements.Add(BindSpread(spread));
            else if (legacyWholeTupleContext && expectedElementType is TsTupleType legacyTuple
                && arrLit.Elements[i] is ArrayLiteralExpressionSyntax nested)
                elements.Add(BindArrayLiteral(nested, legacyTuple, constContext: false, legacyWholeTupleContext: true));
            else if (expectedElementType != null)
                elements.Add(CoerceForBigInt(BindExpressionWithExpectedType(arrLit.Elements[i], expectedElementType), expectedElementType));
            else if (constContext)
                elements.Add(BindExpressionForConstInference(arrLit.Elements[i]));
            else
                elements.Add(BindExpression(arrLit.Elements[i]));
        }

        var firstNormalElement = elements.FirstOrDefault(e => e is not BoundSpreadExpression);
        var elementType = expectedElementType ??
            (constContext
                ? NormalizeUnion(elements.Where(e => e is not BoundSpreadExpression).Select(e => e.Type))
                : WidenLiteralType(firstNormalElement?.Type ?? TsType.Any));

        for (int i = expectedElementType != null ? 0 : 1; i < elements.Count; i++)
        {
            if (elements[i] is BoundSpreadExpression)
                continue;

            var candidateType = expectedElementType != null || constContext
                ? elements[i].Type
                : WidenLiteralType(elements[i].Type);
            if (!TsType.IsCompatibleWith(candidateType, elementType))
            {
                _diagnostics.Error(
                    $"Array element {i + 1} has type '{candidateType}', expected '{elementType}'",
                    arrLit.Elements[i].Range.Start);
            }
        }

        return new BoundArrayLiteralExpression(elements, new TsArrayType(elementType, isReadonly: constContext));
    }

    private static string OneElementTupleHint(TsTupleType tuple)
    {
        if (tuple.ElementTypes.Count != 1) return "";
        var name = tuple.ElementTypes[0].Name;
        if (name.Contains("$anon") || name.EndsWith("?")) return "";
        if (name.IndexOfAny(new[] { '|', '&', '=', '?' }) >= 0) name = $"({name})";
        return $"; '{tuple.Name}' is a one-element tuple, use '{name}[]' for a list";
    }

    private BoundArrayLiteralExpression BindContextualTupleLiteral(ArrayLiteralExpressionSyntax arrLit, TsTupleType tuple)
    {
        var elements = new List<BoundNode>(arrLit.Elements.Count);
        if (arrLit.Elements.Count != tuple.ElementTypes.Count)
        {
            _diagnostics.Error(
                $"Tuple literal arity mismatch: expected {tuple.ElementTypes.Count}, got {arrLit.Elements.Count}" +
                OneElementTupleHint(tuple),
                arrLit.Range.Start);
        }

        for (int i = 0; i < arrLit.Elements.Count; i++)
        {
            var cell = arrLit.Elements[i];
            if (i >= tuple.ElementTypes.Count)
            {
                elements.Add(BindExpression(cell));
                continue;
            }

            var expected = tuple.ElementTypes[i];
            var bound = BindExpressionWithExpectedType(cell, expected);
            elements.Add(bound);

            // Symmetric compatibility would treat a primitive as proof of a singleton.
            // IsAssignableTo already accepts any and never at their source types.
            var compatible = expected is TsLiteralType
                ? bound.Type.IsAssignableTo(expected)
                : TsType.IsCompatibleWith(bound.Type, expected);
            if (!compatible)
            {
                _diagnostics.Error(
                    $"Tuple position {i + 1} has type '{bound.Type}', expected '{expected}'",
                    cell.Range.Start);
            }
        }

        return new BoundArrayLiteralExpression(elements, tuple);
    }

    private BoundIndexExpression BindIndexExpression(IndexExpressionSyntax indexExpr)
    {
        var obj = BindReceiver(indexExpr.Object, indexExpr.ContinuesChain || indexExpr.IsNullConditional);
        if (ReferenceEquals(obj.Type, _nativeTextEncoder))
            _diagnostics.Error("Native TextEncoder does not support computed member access", indexExpr.Range.Start);
        var index = BindExpression(indexExpr.Index);
        var indexType = WidenLiteralType(index.Type);
        var objType = EffectiveIndexReceiver(obj.Type, indexExpr.IsNullConditional);

        var classIndexSignature = objType is TsClassType cls
            ? cls.IndexSignatures.FirstOrDefault(sig => IsIndexKeyCompatible(indexType, sig.KeyType))
            : null;

        var resultType = objType switch
        {
            TsArrayType arr => arr.ElementType,
            TsClassType { Name: "Uint8Array" } => TsType.Number,
            TsClassType when classIndexSignature != null => classIndexSignature.ValueType,
            TsTupleType tuple when index is BoundLiteralExpression { Value: int constIdx } &&
                constIdx >= 0 && constIdx < tuple.ElementTypes.Count => tuple.ElementTypes[constIdx],
            TsRecordType record => record.ValueType,
            TsTupleType tuple => tuple.UnifiedElementType(),
            TsMapType map => new TsNullableType(map.ValueType),
            TsPrimitiveType { Name: "string" } => TsType.String,
            TsStringBoxType when indexType is TsPrimitiveType { IsNumericType: true } => new TsUnionType([TsType.String, TsType.Undefined]),
            _ => TsType.Any
        };

        if (IsNativeBigIntRoot(obj) &&
            (index is BoundLiteralExpression { Value: string literal } && IsBigIntStatic(literal) ||
             index.Type is TsLiteralType { Value: string key } && IsBigIntStatic(key)))
            resultType = BigIntStaticSignature();

        if (IsProvenNativeStringRawRoot(obj) &&
            (index is BoundLiteralExpression { Value: "raw" } ||
             index.Type is TsLiteralType { BaseType: TsPrimitiveType { Name: "string" }, Value: "raw" }))
            resultType = NativeStringRawSignature();

        // Keep the bound index for runtime evaluation, but a singleton key can
        // name the same primitive String method as a dotted access.
        if ((objType == TsType.String || objType is TsStringBoxType or TsLiteralType { BaseType: TsPrimitiveType { Name: "string" } }) &&
            index.Type is TsLiteralType { BaseType: TsPrimitiveType { Name: "string" }, Value: string name })
        {
            var member = BindStringMember(name, indexExpr.Index.Range, objType is TsStringBoxType);
            if (member is MethodSymbol method)
                resultType = FunctionTypeOf(method.Parameters, method.Type, method.HasDynamicSignature);
            else if (objType is TsStringBoxType)
            {
                if (member is PropertySymbol property)
                    resultType = property.Type;
                else if (int.TryParse(name, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var position) &&
                    position >= 0 && name == position.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    resultType = new TsUnionType([TsType.String, TsType.Undefined]);
            }
        }

        if ((objType is TsArrayType || objType is TsClassType { Name: "Uint8Array" }) &&
            indexType is not TsPrimitiveType { IsNumericType: true } &&
            indexType is not TsAnyType)
        {
            _diagnostics.Error($"Index must be numeric, got '{indexType}'",
                indexExpr.Index.Range.Start);
        }
        else if (objType is TsRecordType keyedRecord && !IsRecordKeyCompatible(indexType, keyedRecord.KeyType))
        {
            _diagnostics.Error($"Index type '{indexType}' is not compatible with Record key '{keyedRecord.KeyType}'",
                indexExpr.Index.Range.Start);
        }
        else if (objType is TsClassType { IndexSignatures.Count: > 0 } && classIndexSignature == null && indexType is not TsAnyType)
        {
            _diagnostics.Error($"Index type '{indexType}' is not compatible with declared index signatures",
                indexExpr.Index.Range.Start);
        }

        if (WrapsChainResult(indexExpr) && resultType is not TsNullableType)
            resultType = new TsNullableType(resultType);
        return new BoundIndexExpression(obj, index, resultType, indexExpr.IsNullConditional)
        {
            IsMapStorage = objType is TsMapType,
            IsSourceIndexRead = true,
            ContinuesChain = indexExpr.ContinuesChain
        };
    }

    private static TsType EffectiveIndexReceiver(TsType type, bool isNullConditional)
    {
        if (type is TsNullableType nullable)
            return nullable.ElementType;
        return isNullConditional && TryRemoveNullish(type, out var nonNullish) ? nonNullish : type;
    }

    private bool IsBuiltinUint8ArrayConstructor(BoundNode node) => node is BoundVariableExpression variable &&
        (ReferenceEquals(variable.Symbol, _builtinUint8ArrayClass) ||
            variable.Symbol is LocalSymbol local && _uint8ConstructorAliases.Contains(local));

    private static bool IsBuiltinStaticNamespace(string name) =>
        name is "Math" or "Number" or "console" or "Array" or "Date" or "Uint8Array" or "JSON";

    private static bool IsIndexKeyCompatible(TsType actual, TsType expected)
    {
        if (actual is TsAnyType || expected is TsAnyType)
            return true;
        if (actual is TsLiteralType literal)
            actual = literal.BaseType;
        if (expected == TsType.String && actual == TsType.String)
            return true;
        if (expected == TsType.Number && actual is TsPrimitiveType { IsNumericType: true })
            return true;
        return TsType.IsCompatibleWith(actual, expected);
    }

    // Type resolution
    public TsType ResolveType(TypeSyntax? typeSyntax)
    {
        if (typeSyntax == null) return TsType.Void;

        return typeSyntax switch
        {
            PrimitiveTypeSyntax prim => TsType.FromToken(prim.TypeKeyword.Kind),
            LiteralTypeSyntax literal => ResolveLiteralType(literal),
            NamedTypeSyntax named => ResolveNamedType(named),
            ArrayTypeSyntax arr => new TsArrayType(ResolveType(arr.ElementType), arr.IsReadonly),
            IndexedAccessTypeSyntax indexed => ResolveIndexedAccessType(indexed),
            MapTypeSyntax map => new TsMapType(ResolveType(map.KeyType), ResolveType(map.ValueType)),
            PromiseTypeSyntax promise => new TsPromiseType(ResolveType(promise.ElementType)),
            NullableTypeSyntax nullable => new TsNullableType(ResolveType(nullable.ElementType)),
            UnionTypeSyntax union => ResolveUnionType(union),
            IntersectionTypeSyntax intersection => ResolveIntersectionType(intersection),
            ConditionalTypeSyntax conditional => ResolveConditionalType(conditional),
            KeyofTypeSyntax keyof => ResolveKeyofType(keyof),
            TypeofTypeSyntax typeQuery => ResolveTypeofType(typeQuery),
            TypePredicateSyntax => TsType.Bool,
            InferTypeSyntax infer => ResolveInferType(infer),
            AssertionTypeSyntax => TsType.Void,
            FunctionTypeSyntax fn => new TsFunctionType(
                fn.Parameters.Select(CreateTypeParameter).ToList(),
                ResolveType(fn.ReturnType)),
            ObjectTypeSyntax anon => ResolveObjectType(anon),
            MappedTypeSyntax mapped => ResolveMappedType(mapped),
            TupleTypeSyntax tuple => new TsTupleType(tuple.ElementTypes.Select(ResolveType).ToList()),
            _ => TsType.Void
        };
    }

    private static TsType ResolveLiteralType(LiteralTypeSyntax literal)
    {
        var token = literal.LiteralToken;
        return token.Kind switch
        {
            TokenKind.StringLiteral => new TsLiteralType(token.Value?.ToString() ?? token.Text, TsType.String),
            TokenKind.IntegerLiteral => ResolveIntegerLiteralType(token),
            TokenKind.FloatLiteral => new TsLiteralType(token.Value ?? 0.0, token.Value is decimal ? TsType.Decimal : TsType.Number),
            TokenKind.TrueLiteral => new TsLiteralType(true, TsType.Bool),
            TokenKind.FalseLiteral => new TsLiteralType(false, TsType.Bool),
            TokenKind.TemplateLiteral => token.Template is { Substitutions.Length: > 0 }
                ? TsType.String
                : new TsLiteralType(token.Template is { } template ? template.Segments[0].Cooked ?? token.Text : token.Text,
                    TsType.String),
            TokenKind.NullLiteral => TsType.Null,
            _ => TsType.Any
        };
    }

    private static TsType ResolveIntegerLiteralType(Token token)
    {
        if (token.Value is BigInteger bigInteger)
            return new TsLiteralType(bigInteger, TsType.BigInt);
        if (token.Value is ulong unsignedLong)
            return new TsLiteralType(
                unsignedLong,
                token.Text.EndsWith("n", StringComparison.Ordinal) ? TsType.BigInt : TsType.UInt64);
        if (token.Value is long longValue)
        {
            return longValue is >= int.MinValue and <= int.MaxValue
                ? new TsLiteralType((int)longValue, TsType.Int32)
                : new TsLiteralType(longValue, TsType.Int64);
        }
        if (token.Value is int intValue)
            return new TsLiteralType(intValue, TsType.Int32);

        return new TsLiteralType(0, TsType.Int32);
    }

    private TsType ResolveConditionalType(ConditionalTypeSyntax conditional)
    {
        var checkType = ResolveType(conditional.CheckType);
        var inferredTypes = new Dictionary<string, TsType>(StringComparer.Ordinal);
        if (TryInferConditionalTypes(checkType, conditional.ExtendsType, inferredTypes))
        {
            _typeValueScopes.Add(inferredTypes);
            try
            {
                return ResolveType(conditional.TrueType);
            }
            finally
            {
                _typeValueScopes.RemoveAt(_typeValueScopes.Count - 1);
            }
        }

        var extendsType = ResolveType(conditional.ExtendsType);

        if (checkType is TsAnyType or TsUnknownType || extendsType is TsAnyType or TsUnknownType)
            return new TsUnionType(DistinctTypes(new[] { ResolveType(conditional.TrueType), ResolveType(conditional.FalseType) }));

        return TsType.IsCompatibleWith(checkType, extendsType)
            ? ResolveType(conditional.TrueType)
            : ResolveType(conditional.FalseType);
    }

    private TsType ResolveInferType(InferTypeSyntax infer)
    {
        _diagnostics.Error($"'infer {infer.Name}' can only be used in the extends clause of a conditional type", infer.Range.Start);
        return TsType.Any;
    }

    private bool TryInferConditionalTypes(TsType actualType, TypeSyntax pattern, Dictionary<string, TsType> inferredTypes)
    {
        switch (pattern)
        {
            case InferTypeSyntax infer:
                inferredTypes[infer.Name] = actualType;
                return true;
            case ArrayTypeSyntax arrayPattern when actualType is TsArrayType actualArray:
                return TryInferConditionalTypes(actualArray.ElementType, arrayPattern.ElementType, inferredTypes);
            case TupleTypeSyntax tuplePattern when actualType is TsTupleType actualTuple &&
                                                   actualTuple.ElementTypes.Count == tuplePattern.ElementTypes.Count:
                for (int i = 0; i < tuplePattern.ElementTypes.Count; i++)
                    if (!TryInferConditionalTypes(actualTuple.ElementTypes[i], tuplePattern.ElementTypes[i], inferredTypes))
                        return false;
                return true;
            case PromiseTypeSyntax promisePattern when actualType is TsPromiseType actualPromise:
                return TryInferConditionalTypes(actualPromise.ElementType, promisePattern.ElementType, inferredTypes);
            case NamedTypeSyntax { Name: "Array", TypeArguments.Count: > 0 } namedArray when actualType is TsArrayType actualNamedArray:
                return TryInferConditionalTypes(actualNamedArray.ElementType, namedArray.TypeArguments[0], inferredTypes);
            case NamedTypeSyntax { Name: "Promise", TypeArguments.Count: > 0 } namedPromise when actualType is TsPromiseType actualNamedPromise:
                return TryInferConditionalTypes(actualNamedPromise.ElementType, namedPromise.TypeArguments[0], inferredTypes);
            case NamedTypeSyntax { Name: "Set", TypeArguments.Count: > 0 } namedSet when actualType is TsSetType actualSet:
                return TryInferConditionalTypes(actualSet.ElementType, namedSet.TypeArguments[0], inferredTypes);
            case NamedTypeSyntax { Name: "Map", TypeArguments.Count: > 1 } namedMap when actualType is TsMapType actualMap:
                return TryInferConditionalTypes(actualMap.KeyType, namedMap.TypeArguments[0], inferredTypes) &&
                       TryInferConditionalTypes(actualMap.ValueType, namedMap.TypeArguments[1], inferredTypes);
            default:
                if (ContainsInferType(pattern))
                    return false;
                return TsType.IsCompatibleWith(actualType, ResolveType(pattern));
        }
    }

    private static bool ContainsInferType(TypeSyntax type)
    {
        if (type is InferTypeSyntax)
            return true;
        return type.GetChildren().OfType<TypeSyntax>().Any(ContainsInferType);
    }

    private TsType ResolveIntersectionType(IntersectionTypeSyntax intersection)
    {
        var members = new List<TsType>();
        foreach (var member in intersection.Types.Select(ResolveType))
        {
            if (member is TsNeverType)
                return TsType.Never;
            if (member is TsIntersectionType nested)
                members.AddRange(nested.Types);
            else if (member is not TsAnyType)
                members.Add(member);
        }

        if (members.Count == 0)
            return TsType.Any;
        if (members.Count == 1)
            return members[0];
        return new TsIntersectionType(DistinctTypes(members));
    }

    private TsType ResolveKeyofType(KeyofTypeSyntax keyof)
    {
        var keys = GetPropertyKeys(ResolveType(keyof.Operand));
        return keys.Count switch
        {
            0 => TsType.Never,
            1 => keys[0],
            _ => new TsUnionType(DistinctTypes(keys))
        };
    }

    private TsType ResolveTypeofType(TypeofTypeSyntax typeQuery)
    {
        var operand = BindExpression(typeQuery.Operand);
        return operand.Type;
    }

    private TsType ResolveIndexedAccessType(IndexedAccessTypeSyntax indexed)
    {
        var objectType = ResolveType(indexed.ObjectType);
        var indexType = ResolveType(indexed.IndexType);
        return ResolveIndexedAccessType(objectType, indexType, indexed.Range.Start);
    }

    private TsType ResolveIndexedAccessType(TsType objectType, TsType indexType, SourceLocation location)
    {
        objectType = objectType is TsGenericType genericObject ? genericObject.Definition : objectType;

        if (indexType is TsUnionType unionIndex)
        {
            var resolved = unionIndex.Types
                .Select(index => ResolveIndexedAccessType(objectType, index, location))
                .Where(type => type is not TsNeverType)
                .ToList();
            return resolved.Count switch
            {
                0 => TsType.Never,
                1 => resolved[0],
                _ => new TsUnionType(DistinctTypes(resolved))
            };
        }

        if (objectType is TsUnionType unionObject)
        {
            var resolved = unionObject.Types
                .Select(type => ResolveIndexedAccessType(type, indexType, location))
                .Where(type => type is not TsNeverType)
                .ToList();
            return resolved.Count switch
            {
                0 => TsType.Never,
                1 => resolved[0],
                _ => new TsUnionType(DistinctTypes(resolved))
            };
        }

        if (objectType is TsIntersectionType intersectionObject)
        {
            var resolved = intersectionObject.Types
                .Select(type => ResolveIndexedAccessType(type, indexType, location))
                .Where(type => type is not TsNeverType)
                .ToList();
            return resolved.Count switch
            {
                0 => TsType.Never,
                1 => resolved[0],
                _ => new TsUnionType(DistinctTypes(resolved))
            };
        }

        if (TryGetLiteralKey(indexType, out var key))
        {
            if (TryGetReadableMemberType(objectType, key, out var memberType))
                return memberType;

            if (int.TryParse(key, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ordinal) && objectType is TsTupleType tuple &&
                ordinal >= 0 && ordinal < tuple.ElementTypes.Count)
                return tuple.ElementTypes[ordinal];
        }

        if (objectType is TsArrayType array && IsNumericIndexType(indexType))
            return array.ElementType;
        if (objectType is TsTupleType tupleType && IsNumericIndexType(indexType))
            return tupleType.UnifiedElementType();
        if (objectType is TsMapType map && TsType.IsCompatibleWith(indexType, map.KeyType))
            return map.ValueType;
        if (TryGetIndexSignatureType(objectType, indexType, out var indexSignatureType))
            return indexSignatureType;

        _diagnostics.Error($"Type '{objectType}' has no index signature for '{indexType}'", location);
        return TsType.Any;
    }

    private TsType ResolveUnionType(UnionTypeSyntax union)
    {
        return NormalizeUnion(union.Types.Select(ResolveType));
    }

    private TsInterfaceType ResolveObjectType(ObjectTypeSyntax objType)
    {
        var iface = new TsInterfaceType($"$anon_{objType.Range.Start.Line}_{objType.Range.Start.Column}");
        foreach (var m in objType.Members)
        {
            var memberType = ResolveType(m.Type);
            if (m.IsOptional && memberType is not TsNullableType)
                memberType = new TsNullableType(memberType);
            iface.Properties[m.Name] = new TsProperty(m.Name, memberType)
            {
                IsReadonly = m.IsReadonly
            };
        }
        return iface;
    }

    private TsInterfaceType ResolveMappedType(MappedTypeSyntax mappedType)
    {
        var iface = new TsInterfaceType($"$mapped_{mappedType.Range.Start.Line}_{mappedType.Range.Start.Column}");
        var keys = GetMappedKeys(ResolveType(mappedType.SourceType));
        foreach (var key in keys)
        {
            if (!TryGetLiteralKey(key, out var propertyName) || string.IsNullOrEmpty(propertyName))
                continue;

            _typeValueScopes.Add(new Dictionary<string, TsType>(StringComparer.Ordinal)
            {
                [mappedType.TypeParameterName] = key
            });
            try
            {
                iface.Properties[propertyName] = new TsProperty(propertyName, ResolveType(mappedType.ValueType));
            }
            finally
            {
                _typeValueScopes.RemoveAt(_typeValueScopes.Count - 1);
            }
        }

        return iface;
    }

    private static List<TsType> GetMappedKeys(TsType sourceType)
    {
        if (sourceType is TsLiteralType)
            return new List<TsType> { sourceType };
        if (sourceType is TsUnionType union && union.Types.All(type => type is TsLiteralType))
            return DistinctTypes(union.Types);
        return GetPropertyKeys(sourceType);
    }

    private static List<TsType> DistinctTypes(IEnumerable<TsType> types)
    {
        var result = new List<TsType>();
        foreach (var type in types)
        {
            if (result.All(existing => !existing.Equals(type)))
                result.Add(type);
        }
        return result;
    }

    private static TsType NormalizeUnion(IEnumerable<TsType> types)
    {
        var members = new List<TsType>();
        foreach (var type in types)
        {
            switch (type)
            {
                case TsNeverType:
                    continue;
                case TsUnknownType:
                    return TsType.Unknown;
                case TsUnionType union:
                    members.AddRange(union.Types);
                    break;
                case TsNullableType nullable:
                    members.Add(nullable.ElementType);
                    members.Add(TsType.Null);
                    break;
                default:
                    members.Add(type);
                    break;
            }
        }

        members = DistinctTypes(members);
        return members.Count switch
        {
            0 => TsType.Never,
            1 => members[0],
            _ => new TsUnionType(members)
        };
    }

    // RT-60: widening of a fresh literal stored in a mutable slot (object-literal property). Literal types read
    // through a variable, member, index or call keep their type (RT-53 fresh-literal rule). An integer literal
    // widens to int32 (its literal base), not number, so { requestId: 4006 } still fits an int32 field.
    private static TsType WidenFreshPropertyType(BoundNode value)
    {
        if (!HasLiteralMember(value.Type))
            return value.Type;
        if (value is BoundVariableExpression or BoundMemberAccessExpression or BoundIndexExpression or BoundCallExpression)
            return value.Type;
        return WidenLiteralType(value.Type);
    }

    private static TsType WidenLiteralType(TsType type)
    {
        return type switch
        {
            TsLiteralType literal => literal.BaseType,
            TsUnionType union => NormalizeUnion(union.Types.Select(WidenLiteralType)),
            TsNullableType nullable => new TsNullableType(WidenLiteralType(nullable.ElementType)),
            _ => type
        };
    }

    private static bool TryGetLiteralKey(TsType type, out string key)
    {
        if (type is TsLiteralType literal)
        {
            key = literal.Value switch { double dv => TypeSharp.Syntax.NumberFormatting.ToJsString(dv), IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture), var o => o?.ToString() ?? "" };
            return literal.BaseType == TsType.String ||
                   literal.BaseType == TsType.Int64 ||
                   literal.BaseType == TsType.Int32 ||
                   literal.BaseType == TsType.Number;
        }

        key = "";
        return false;
    }

    private static bool IsNumericIndexType(TsType type) =>
        type == TsType.Number ||
        type == TsType.Int8 ||
        type == TsType.UInt8 ||
        type == TsType.Int16 ||
        type == TsType.UInt16 ||
        type == TsType.Int32 ||
        type == TsType.UInt32 ||
        type == TsType.Int64 ||
        type == TsType.UInt64 ||
        type is TsLiteralType { BaseType: TsPrimitiveType { IsNumericType: true } };

    private static bool TryGetIndexSignatureType(TsType objectType, TsType indexType, out TsType resultType)
    {
        objectType = objectType is TsGenericType generic ? generic.Definition : objectType;
        if (objectType is TsClassType cls)
        {
            var match = cls.IndexSignatures.FirstOrDefault(sig => IsIndexKeyCompatible(indexType, sig.KeyType));
            if (match != null)
            {
                resultType = match.ValueType;
                return true;
            }
        }

        resultType = TsType.Void;
        return false;
    }

    private static bool TryGetReadableMemberType(TsType source, string name, out TsType type)
    {
        source = source is TsGenericType generic ? generic.Definition : source;

        switch (source)
        {
            case TsClassType cls:
                for (var current = cls; current != null; current = current.BaseType)
                {
                    if (current.Fields.TryGetValue(name, out var field) && !field.IsPrivateName)
                    {
                        type = field.Type;
                        return true;
                    }
                    if (current.Properties.TryGetValue(name, out var property) && !property.IsPrivateName)
                    {
                        type = property.Type;
                        return true;
                    }
                    if (current.Methods.TryGetValue(name, out var method) && !method.IsPrivateName)
                    {
                        type = new TsFunctionType(method.Parameters, method.ReturnType);
                        return true;
                    }
                }
                break;
            case TsInterfaceType iface:
                foreach (var (declaring, baseMap) in iface.Bases())
                {
                    if (declaring.Properties.TryGetValue(name, out var ifaceProperty))
                    {
                        type = ifaceProperty.WithMap(baseMap).Type;
                        return true;
                    }
                    if (declaring.Methods.TryGetValue(name, out var ifaceMethod))
                    {
                        var seen = ifaceMethod.WithMap(baseMap);
                        type = new TsFunctionType(seen.Parameters, seen.ReturnType);
                        return true;
                    }
                }
                break;
            case TsArrayType array:
                if (name == "length")
                {
                    type = TsType.Int32;
                    return true;
                }
                if (int.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
                {
                    type = array.ElementType;
                    return true;
                }
                break;
            case TsTupleType tuple:
                if (int.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index) && index >= 0 && index < tuple.ElementTypes.Count)
                {
                    type = tuple.ElementTypes[index];
                    return true;
                }
                if (name == "length")
                {
                    type = TsType.Int32;
                    return true;
                }
                break;
        }

        type = TsType.Void;
        return false;
    }

    private static List<TsType> GetPropertyKeys(TsType type)
    {
        type = type is TsGenericType generic ? generic.Definition : type;
        var keys = new List<TsType>();
        void AddName(string name) => keys.Add(new TsLiteralType(name, TsType.String));

        switch (type)
        {
            case TsClassType cls:
                for (var current = cls; current != null; current = current.BaseType)
                {
                    foreach (var field in current.Fields.Values.Where(f => !f.IsPrivateName))
                        AddName(field.Name);
                    foreach (var property in current.Properties.Values.Where(p => !p.IsPrivateName))
                        AddName(property.Name);
                    foreach (var method in current.Methods.Values.Where(m => !m.IsPrivateName))
                        AddName(method.Name);
                    foreach (var signature in current.IndexSignatures)
                        keys.Add(signature.KeyType);
                }
                break;
            case TsInterfaceType iface:
                foreach (var property in iface.Properties.Values)
                    AddName(property.Name);
                foreach (var method in iface.Methods.Values)
                    AddName(method.Name);
                foreach (var (declaring, _) in iface.Bases().Skip(1))
                {
                    foreach (var property in declaring.Properties.Values)
                        AddName(property.Name);
                    foreach (var method in declaring.Methods.Values)
                        AddName(method.Name);
                }
                break;
            case TsRecordType record:
                keys.Add(record.KeyType);
                break;
            case TsArrayType:
                keys.Add(TsType.Number);
                AddName("length");
                break;
            case TsTupleType tuple:
                for (int i = 0; i < tuple.ElementTypes.Count; i++)
                    AddName(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                AddName("length");
                break;
            case TsUnionType union:
                foreach (var member in union.Types)
                    keys.AddRange(GetPropertyKeys(member));
                break;
            case TsIntersectionType intersection:
                foreach (var member in intersection.Types)
                    keys.AddRange(GetPropertyKeys(member));
                break;
        }

        return DistinctTypes(keys);
    }

    private TsTypeParameter CreateTypeParameterType(GenericParameterSyntax parameter)
    {
        var typeParameter = new TsTypeParameter(parameter.Name, parameter.IsConst);
        if (parameter.Constraints.Count > 0)
            typeParameter.Constraint = ResolveType(parameter.Constraints[0]);
        if (parameter.DefaultType != null)
            typeParameter.DefaultType = ResolveType(parameter.DefaultType);
        return typeParameter;
    }

    private static TsTypeParameter CloneTypeParameter(TsTypeParameter parameter) =>
        new(parameter.Name, parameter.IsConst)
        {
            Constraint = parameter.Constraint,
            DefaultType = parameter.DefaultType
        };

    private void PushTypeParameters(IEnumerable<GenericParameterSyntax> parameters)
    {
        var parameterList = parameters.ToList();
        var scope = new Dictionary<string, TsTypeParameter>(StringComparer.Ordinal);
        foreach (var p in parameterList)
            scope[p.Name] = new TsTypeParameter(p.Name, p.IsConst);
        _typeParameterScopes.Add(scope);

        foreach (var p in parameterList)
        {
            var parameter = scope[p.Name];
            if (p.Constraints.Count > 0)
                parameter.Constraint = ResolveType(p.Constraints[0]);
            if (p.DefaultType != null)
                parameter.DefaultType = ResolveType(p.DefaultType);
        }
    }

    private void PopTypeParameters()
    {
        if (_typeParameterScopes.Count > 0)
            _typeParameterScopes.RemoveAt(_typeParameterScopes.Count - 1);
    }

    private TsTypeParameter? LookupTypeParameter(string name)
    {
        for (int i = _typeParameterScopes.Count - 1; i >= 0; i--)
        {
            if (_typeParameterScopes[i].TryGetValue(name, out var param))
                return param;
        }
        return null;
    }

    private Symbol? BindMapMember(TsMapType mapType, string name, SourceRange range)
    {
        switch (name)
        {
            case "size":
                return new PropertySymbol("size", TsType.Number, range) { IsReadonly = true };
            case "set":
            {
                var set = new MethodSymbol("set", mapType, range) { DeclaringClassName = "Map" };
                set.Parameters.Add(new ParameterSymbol("key", mapType.KeyType, range));
                set.Parameters.Add(new ParameterSymbol("value", mapType.ValueType, range));
                return set;
            }
            case "get":
            {
                var get = new MethodSymbol("get", new TsNullableType(mapType.ValueType), range) { DeclaringClassName = "Map" };
                get.Parameters.Add(new ParameterSymbol("key", mapType.KeyType, range));
                return get;
            }
            case "has":
            {
                var has = new MethodSymbol("has", TsType.Bool, range) { DeclaringClassName = "Map" };
                has.Parameters.Add(new ParameterSymbol("key", mapType.KeyType, range));
                return has;
            }
            case "delete":
            {
                var delete = new MethodSymbol("delete", TsType.Bool, range) { DeclaringClassName = "Map" };
                delete.Parameters.Add(new ParameterSymbol("key", mapType.KeyType, range));
                return delete;
            }
            case "clear":
                return new MethodSymbol("clear", TsType.Void, range) { DeclaringClassName = "Map" };
            case "values":
                return new MethodSymbol("values", new TsArrayType(mapType.ValueType), range) { DeclaringClassName = "Map" };
            case "keys":
                return new MethodSymbol("keys", new TsArrayType(mapType.KeyType), range) { DeclaringClassName = "Map" };
            case "entries":
                return new MethodSymbol(
                    "entries",
                    new TsArrayType(new TsTupleType(new List<TsType> { mapType.KeyType, mapType.ValueType })),
                    range)
                { DeclaringClassName = "Map" };
            case "forEach":
            {
                var forEach = new MethodSymbol("forEach", TsType.Void, range) { DeclaringClassName = "Map" };
                forEach.Parameters.Add(new ParameterSymbol("callback", TsType.Any, range));
                forEach.Parameters.Add(new ParameterSymbol("thisArg", TsType.Any, range) { HasDefault = true });
                return forEach;
            }
            default:
                return null;
        }
    }

    private Symbol? BindSetMember(TsSetType setType, string name, SourceRange range)
    {
        switch (name)
        {
            case "size":
                return new PropertySymbol("size", TsType.Number, range) { IsReadonly = true };
            case "add":
            {
                var add = new MethodSymbol("add", setType, range) { DeclaringClassName = "Set" };
                add.Parameters.Add(new ParameterSymbol("value", setType.ElementType, range));
                return add;
            }
            case "has":
            {
                var has = new MethodSymbol("has", TsType.Bool, range) { DeclaringClassName = "Set" };
                has.Parameters.Add(new ParameterSymbol("value", setType.ElementType, range));
                return has;
            }
            case "delete":
            {
                var delete = new MethodSymbol("delete", TsType.Bool, range) { DeclaringClassName = "Set" };
                delete.Parameters.Add(new ParameterSymbol("value", setType.ElementType, range));
                return delete;
            }
            case "clear":
                return new MethodSymbol("clear", TsType.Void, range) { DeclaringClassName = "Set" };
            case "values":
            case "keys":
                return new MethodSymbol(name, new TsArrayType(setType.ElementType), range) { DeclaringClassName = "Set" };
            case "entries":
                return new MethodSymbol(
                    "entries",
                    new TsArrayType(new TsTupleType(new List<TsType> { setType.ElementType, setType.ElementType })),
                    range)
                { DeclaringClassName = "Set" };
            case "forEach":
            {
                var forEach = new MethodSymbol("forEach", TsType.Void, range) { DeclaringClassName = "Set" };
                forEach.Parameters.Add(new ParameterSymbol("callback", TsType.Any, range));
                forEach.Parameters.Add(new ParameterSymbol("thisArg", TsType.Any, range) { HasDefault = true });
                return forEach;
            }
            default:
                return null;
        }
    }

    private TsType ResolveNamedType(NamedTypeSyntax named) => ResolveNamedType(named, out _, out _);

    private TsType ResolveNamedType(NamedTypeSyntax named, out bool intrinsicArray, out bool ordinaryClassBranch) =>
        ResolveNamedType(named, out intrinsicArray, out ordinaryClassBranch, out _);

    private TsType ResolveNamedType(NamedTypeSyntax named, out bool intrinsicArray, out bool ordinaryClassBranch,
        out bool builtinErrorFallback)
    {
        intrinsicArray = false;
        ordinaryClassBranch = false;
        builtinErrorFallback = false;
        if (named.Name == "null")
            return TsType.Null;
        if (named.Name == "undefined")
            return TsType.Undefined;
        if (named.Name == "unknown")
            return TsType.Unknown;
        if (named.Name == "never")
            return TsType.Never;
        if (named.Name == "symbol")
            return TsType.Symbol;

        for (int i = _typeValueScopes.Count - 1; i >= 0; i--)
        {
            if (_typeValueScopes[i].TryGetValue(named.Name, out var typeValue))
                return typeValue;
        }

        if (LookupTypeParameter(named.Name) is TsTypeParameter typeParam)
            return typeParam;

        if (named.Name == "Array")
        {
            intrinsicArray = true;
            return new TsArrayType(named.TypeArguments.Count > 0
                ? ResolveType(named.TypeArguments[0])
                : TsType.Any);
        }

        if (named.Name == "ReadonlyArray")
        {
            return new TsArrayType(
                named.TypeArguments.Count > 0 ? ResolveType(named.TypeArguments[0]) : TsType.Any,
                isReadonly: true);
        }

        if (named.Name == "Promise")
        {
            return new TsPromiseType(named.TypeArguments.Count > 0
                ? ResolveType(named.TypeArguments[0])
                : TsType.Any);
        }

        if (named.Name == "Map")
        {
            return new TsMapType(
                named.TypeArguments.Count > 0 ? ResolveType(named.TypeArguments[0]) : TsType.Any,
                named.TypeArguments.Count > 1 ? ResolveType(named.TypeArguments[1]) : TsType.Any);
        }

        if (named.Name == "Set")
        {
            return new TsSetType(
                named.TypeArguments.Count > 0 ? ResolveType(named.TypeArguments[0]) : TsType.Any);
        }

        if (named.Name is "Uint8Array" or "Uint8ClampedArray")
            return _classTypes.TryGetValue("Uint8Array", out var bytesType)
                ? bytesType
                : new TsClassType("Uint8Array");

        if (named.Name == "ArrayBuffer")
            return _classTypes.TryGetValue("ArrayBuffer", out var bufferType)
                ? bufferType
                : new TsClassType("ArrayBuffer");

        if (_typeAliasDeclarations.TryGetValue(named.Name, out var aliasDeclaration))
        {
            return ResolveTypeAliasReference(named, aliasDeclaration);
        }

        if (_typeAliases.TryGetValue(named.Name, out var aliased))
            return aliased;

        bool exactRecord = named.Name == "Record" && named.TypeArguments is
            [PrimitiveTypeSyntax { TypeKeyword.Kind: TokenKind.StringKeyword },
             PrimitiveTypeSyntax { TypeKeyword.Kind: TokenKind.NumberKeyword }];

        if (!exactRecord && _symbolTable.Lookup(named.Name) is LocalSymbol { Type: TsClassType localClassType })
            return localClassType;

        // User-declared interfaces shadow same-named builtin classes (a repo
        // defining its own `Map` interface must win over the builtin).
        if (_interfaceTypes.TryGetValue(named.Name, out var userIface))
        {
            if (named.TypeArguments.Count > 0)
            {
                var typeArgs = named.TypeArguments.Select(ResolveType).ToList();
                return new TsGenericType(userIface, typeArgs);
            }
            return userIface;
        }

        var classType = exactRecord
            ? FindRecordClassDeclaration()
            : _classTypes.GetValueOrDefault(named.Name);
        if (classType != null)
        {
            if (named.TypeArguments.Count > 0)
            {
                var typeArgs = named.TypeArguments.Select(ResolveType).ToList();
                return new TsGenericType(classType, typeArgs);
            }
            ordinaryClassBranch = true;
            return classType;
        }

        if (_interfaceTypes.TryGetValue(named.Name, out var ifaceType))
        {
            if (named.TypeArguments.Count > 0)
            {
                var typeArgs = named.TypeArguments.Select(ResolveType).ToList();
                return new TsGenericType(ifaceType, typeArgs);
            }
            return ifaceType;
        }

        if (_enumTypes.TryGetValue(named.Name, out var enumType))
            return enumType;

        if (exactRecord)
            return new TsRecordType(TsType.String, TsType.Number);

        if (named.Name == "Record")
            return ResolveRecordType(named);

        if (named is { Name: "String", TypeArguments.Count: 0 })
            return TsStringBoxType.Instance;

        if (IsBuiltinErrorName(named.Name) && named.TypeArguments.Count == 0)
        {
            builtinErrorFallback = named.Name == "Error";
            return BuiltinErrorType(named.Name);
        }

        return new TsClassType(named.Name);
    }

    // RT-37: `Record<K, V>` (including the exact `Record<string, number>`, RT-42), only when no user declaration
    // named Record shadows it: those return earlier in ResolveNamedType).
    private TsType ResolveRecordType(NamedTypeSyntax named)
    {
        if (named.TypeArguments.Count != 2)
        {
            _diagnostics.Error($"Type 'Record' requires 2 type arguments, got {named.TypeArguments.Count}", named.Range.Start);
            return TsType.Any;
        }

        var key = ResolveType(named.TypeArguments[0]);
        var value = ResolveType(named.TypeArguments[1]);
        var members = key is TsUnionType keyUnion ? keyUnion.Types : [key];

        if (members.Any(m => m is TsPrimitiveType { Name: "string" } or TsAnyType))
            return new TsRecordType(TsType.String, value);
        if (members.Any(m => m is TsPrimitiveType { IsNumericType: true }) &&
            members.All(m => m is TsPrimitiveType { IsNumericType: true } or TsLiteralType { BaseType: TsPrimitiveType { IsNumericType: true } }))
            return new TsRecordType(TsType.Number, value);

        if (key is TsTypeParameter or TsEnumType)
            return new TsRecordType(key, value);

        if (members.Count > 0 && members.All(m => m is TsLiteralType { Value: string or int or long or double }))
        {
            var expanded = new TsInterfaceType($"Record<{key.Name}, {value.Name}>");
            foreach (var member in members.Cast<TsLiteralType>())
            {
                var name = Convert.ToString(member.Value, System.Globalization.CultureInfo.InvariantCulture)!;
                expanded.Properties[name] = new TsProperty(name, value);
            }
            return expanded;
        }

        _diagnostics.Error($"Record key type '{key.Name}' must be string, number or a literal union", named.Range.Start);
        return new TsRecordType(TsType.String, value);
    }

    private TsType ResolveTypeAliasReference(NamedTypeSyntax named, TypeAliasDeclarationSyntax alias)
    {
        if (alias.GenericParameters.Count > 0 && named.TypeArguments.Count > alias.GenericParameters.Count)
        {
            _diagnostics.Error(
                $"Type alias '{alias.Name}' expected {alias.GenericParameters.Count} type argument(s), got {named.TypeArguments.Count}",
                named.Range.Start);
            return TsType.Any;
        }

        if (alias.GenericParameters.Count == 0)
        {
            if (_typeAliases.TryGetValue(alias.Name, out var cached))
                return cached;

            if (!_resolvingTypeAliases.Add(alias.Name))
            {
                _diagnostics.Error($"Recursive type alias '{alias.Name}' cannot be resolved", named.Range.Start);
                return TsType.Any;
            }

            try
            {
                var resolved = ResolveType(alias.Type);
                _typeAliases[alias.Name] = resolved;
                return resolved;
            }
            finally
            {
                _resolvingTypeAliases.Remove(alias.Name);
            }
        }

        var mappedArguments = ResolveGenericTypeArguments(alias.Name, alias.GenericParameters, named.TypeArguments, named.Range.Start);

        _typeValueScopes.Add(mappedArguments);
        try
        {
            return ResolveType(alias.Type);
        }
        finally
        {
            _typeValueScopes.RemoveAt(_typeValueScopes.Count - 1);
        }
    }

    private Dictionary<string, TsType> ResolveGenericTypeArguments(
        string ownerName,
        IReadOnlyList<GenericParameterSyntax> parameters,
        IReadOnlyList<TypeSyntax> providedArguments,
        SourceLocation location)
    {
        var result = new Dictionary<string, TsType>(StringComparer.Ordinal);
        for (int i = 0; i < parameters.Count; i++)
        {
            var parameter = parameters[i];
            TsType argumentType;
            if (i < providedArguments.Count)
            {
                argumentType = ResolveType(providedArguments[i]);
            }
            else if (parameter.DefaultType != null)
            {
                _typeValueScopes.Add(new Dictionary<string, TsType>(result, StringComparer.Ordinal));
                try
                {
                    argumentType = ResolveType(parameter.DefaultType);
                }
                finally
                {
                    _typeValueScopes.RemoveAt(_typeValueScopes.Count - 1);
                }
            }
            else
            {
                _diagnostics.Error(
                    $"Type alias '{ownerName}' expected {parameters.Count} type argument(s), got {providedArguments.Count}",
                    location);
                argumentType = TsType.Any;
            }

            if (parameter.Constraints.Count > 0)
            {
                _typeValueScopes.Add(new Dictionary<string, TsType>(result, StringComparer.Ordinal));
                try
                {
                    var constraint = ResolveType(parameter.Constraints[0]);
                    if (!TsType.IsCompatibleWith(argumentType, constraint))
                    {
                        _diagnostics.Error(
                            $"Type argument '{argumentType}' does not satisfy constraint '{constraint}' for '{parameter.Name}'",
                            location);
                    }
                }
                finally
                {
                    _typeValueScopes.RemoveAt(_typeValueScopes.Count - 1);
                }
            }

            result[parameter.Name] = argumentType;
        }

        return result;
    }

    // Type inference helpers
    private TsType InferBinaryResultType(TsType left, TsType right, TokenKind op)
    {
        if (op is TokenKind.PipePipe or TokenKind.AmpersandAmpersand)
            return InferLogicalResultType(left, right, op == TokenKind.PipePipe);
        var widenedLeft = WidenLiteralType(left);
        var widenedRight = WidenLiteralType(right);

        if (op == TokenKind.QuestionQuestion)
            return InferNullishResultType(left, right);

        left = widenedLeft;
        right = widenedRight;

        if (left is TsAnyType || right is TsAnyType)
        {
            // Comparisons stay bool; arithmetic on a dynamic operand stays
            // dynamic so declared annotations (e.g. int64) keep accepting it.
            return op switch
            {
                TokenKind.DoubleEquals or TokenKind.TripleEquals or TokenKind.StrictNotEquals or
                TokenKind.NotEquals or TokenKind.LessThan or TokenKind.GreaterThan or
                TokenKind.LessOrEqual or TokenKind.GreaterOrEqual or
                TokenKind.AmpersandAmpersand or TokenKind.PipePipe or TokenKind.InKeyword => TsType.Bool,
                _ => TsType.Any
            };
        }

        if (op == TokenKind.Plus && (left == TsType.String || right == TsType.String))
            return TsType.String;

        if (left == TsType.BigInt || right == TsType.BigInt)
        {
            if (op is TokenKind.DoubleEquals or TokenKind.TripleEquals or TokenKind.StrictNotEquals or
                TokenKind.NotEquals or TokenKind.LessThan or TokenKind.GreaterThan or
                TokenKind.LessOrEqual or TokenKind.GreaterOrEqual)
                return TsType.Bool;

            return left == TsType.BigInt && right == TsType.BigInt
                ? TsType.BigInt
                : TsType.Void;
        }

        return op switch
        {
            TokenKind.DoubleEquals or TokenKind.TripleEquals or TokenKind.StrictNotEquals or
            TokenKind.NotEquals or TokenKind.LessThan or TokenKind.GreaterThan or
            TokenKind.LessOrEqual or TokenKind.GreaterOrEqual or
            TokenKind.AmpersandAmpersand or TokenKind.PipePipe or TokenKind.InKeyword => TsType.Bool,

            TokenKind.StarStar => TsType.Number,
            TokenKind.Slash or TokenKind.Percent when IsIntegerClass(left) && IsIntegerClass(right) => TsType.Number,
            _ => left.IsNumeric && right.IsNumeric ? WiderNumeric(left, right) : TsType.Void
        };
    }

    // RT-135b: `A ?? B` is NonNullish(A) joined with B (tsc: the left type itself when it cannot be nullish).
    private TsType InferNullishResultType(TsType left, TsType right)
    {
        if (left is TsAnyType) return TsType.Any;
        if (!MayBeNullish(left)) return left;
        if (right is TsAnyType) return TsType.Any;
        var core = NonNullishPart(left);
        if (right is TsTypeParameter rightParameter && core is not TsNeverType && core is not TsTypeParameter)
        {
            // A type parameter that inference left unresolved (`run(() => "ab")`) is not a type to build a union from: keep
            // the non-null left. A parameter declared by the enclosing function or class is a real type: `number | T`.
            return IsDeclaredTypeParameter(rightParameter)
                ? ReduceLogicalUnion(new List<TsType> { core, rightParameter })
                : core;
        }
        return InferConditionalResultType(core, right);
    }

    // The signature pass and the body pass of a function push separate TsTypeParameter instances for the same declaration, so
    // a declared parameter is recognised by name (an unresolved parameter of another generic callee that happens to share
    // the name of an enclosing one is then kept as a union member too: a loud result, never a silent one).
    private bool IsDeclaredTypeParameter(TsTypeParameter parameter) =>
        _typeParameterScopes.Any(scope => scope.ContainsKey(parameter.ParameterName));

    // tsc types the right operand of `??` by the contextual type of the whole expression, else by the type of the left;
    // the engine only passes an expected type to fresh array/object literals, so keep the members of the left that such a
    // literal can take (an array literal next to a `bigint | undefined` left has no context).
    private static TsType? ContextualTypeForNullishRight(ExpressionSyntax right, TsType core)
    {
        bool array = false, obj = false;
        void Scan(ExpressionSyntax e)
        {
            switch (e)
            {
                case ArrayLiteralExpressionSyntax: array = true; break;
                case ObjectLiteralExpressionSyntax: obj = true; break;
                case ConditionalExpressionSyntax c: Scan(c.WhenTrue); Scan(c.WhenFalse); break;
                case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.QuestionQuestion or TokenKind.PipePipe or TokenKind.AmpersandAmpersand } b: Scan(b.Right); break;
            }
        }
        Scan(right);
        if (!array && !obj) return null;
        var members = core is TsUnionType u ? u.Types : new List<TsType> { core };
        var kept = members.Where(m => array && m is TsArrayType or TsTupleType || obj && m is TsInterfaceType or TsClassType)
            .Where(m => LiteralsMayFit(right, m)).ToList();
        return kept.Count == 0 ? null : kept.Count == 1 ? kept[0] : new TsUnionType(kept);
    }

    // True unless a fresh literal in `expression` visibly disagrees with `context` (a string next to `number[]`, an extra or
    // missing property): the context is a hint, so a literal that does not fit it is bound without one and joined afterwards.
    private static bool LiteralsMayFit(ExpressionSyntax expression, TsType context)
    {
        switch (expression)
        {
            case ConditionalExpressionSyntax c: return LiteralsMayFit(c.WhenTrue, context) && LiteralsMayFit(c.WhenFalse, context);
            case BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.QuestionQuestion or TokenKind.PipePipe or TokenKind.AmpersandAmpersand } b:
                return LiteralsMayFit(b.Right, context);
            case ArrayLiteralExpressionSyntax array when context is TsArrayType arrayType:
                return array.Elements.All(e => e is SpreadExpressionSyntax || ElementMayFit(e, arrayType.ElementType));
            case ArrayLiteralExpressionSyntax array when context is TsTupleType tuple:
                return array.Elements.Count == tuple.ElementTypes.Count &&
                       array.Elements.Select((e, i) => e is not SpreadExpressionSyntax && ElementMayFit(e, tuple.ElementTypes[i])).All(x => x);
            // A spread or computed key supplies members that BindObjectLiteral does not credit against an expected
            // interface (`const w: Cfg = { ...DEF }` is rejected the same way), so such a literal gets no context.
            case ObjectLiteralExpressionSyntax obj when obj.Properties.Any(p => p is ObjectSpreadPropertySyntax or ComputedObjectPropertySyntax):
                return false;
            case ObjectLiteralExpressionSyntax obj when context is TsInterfaceType iface:
                return obj.Properties.All(p => iface.TryFindProperty(p.Key, out var prop)
                           ? p.Value == null || ElementMayFit(p.Value, prop.Type)
                           : iface.TryFindMethod(p.Key, out _)) &&
                       iface.AllProperties().All(p => p.Type is TsNullableType || obj.Properties.Any(q => q.Key == p.Name)) &&
                       iface.AllMethods().All(m => obj.Properties.Any(q => q.Key == m.Name));
            case ObjectLiteralExpressionSyntax: return context is TsClassType; // class context: left to the existing check
            default: return true;
        }
    }

    private static bool ElementMayFit(ExpressionSyntax element, TsType type)
    {
        if (type is TsAnyType or TsTypeParameter or TsUnknownType) return true;
        if (type is TsNullableType n) return ElementMayFit(element, n.ElementType);
        if (type is TsUnionType u) return u.Types.Any(t => ElementMayFit(element, t));
        switch (element)
        {
            case LiteralExpressionSyntax lit:
                return lit.Token.Kind switch
                {
                    TokenKind.IntegerLiteral or TokenKind.FloatLiteral => type.IsNumeric || type is TsLiteralType { BaseType.IsNumeric: true },
                    TokenKind.StringLiteral => type is TsPrimitiveType { Name: "string" } or TsLiteralType { BaseType: TsPrimitiveType { Name: "string" } },
                    TokenKind.TrueLiteral or TokenKind.FalseLiteral => type is TsPrimitiveType { Name: "bool" } or TsLiteralType { BaseType: TsPrimitiveType { Name: "bool" } },
                    _ => true
                };
            case ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax:
                return type is TsArrayType or TsTupleType or TsInterfaceType or TsClassType && LiteralsMayFit(element, type);
            default:
                return true;
        }
    }

    private static bool MayBeNullish(TsType type) => type switch
    {
        TsNullableType or TsNullType or TsUndefinedType or TsUnknownType => true,
        TsPrimitiveType { Name: "void" } => true,
        TsUnionType union => union.Types.Any(MayBeNullish),
        _ => false
    };

    private static TsType NonNullishPart(TsType type)
    {
        var members = new List<TsType>();
        void Add(TsType t)
        {
            switch (t)
            {
                case TsNullableType n: Add(n.ElementType); break;
                case TsNullType or TsUndefinedType or TsNeverType: break;
                case TsPrimitiveType { Name: "void" }: break;
                case TsUnionType u: foreach (var m in u.Types) Add(m); break;
                default: members.Add(t); break;
            }
        }
        Add(type);
        return members.Count == 0 ? TsType.Never : members.Count == 1 ? members[0] : ReduceLogicalUnion(members);
    }

    // RT-53: `A || B` is Truthy(A) | B and `A && B` is Falsy(A) | B: the value of an operand, never a coerced bool.
    private static TsType InferLogicalResultType(TsType left, TsType right, bool isOr)
    {
        if (left is TsAnyType || right is TsAnyType)
            return TsType.Any;
        if ((left is NativeTextEncoderType || right is NativeTextEncoderType) && !ReferenceEquals(left, right))
            return TsType.Any;
        var members = new List<TsType>();
        members.AddRange(LogicalLeftMembers(left, isOr));
        members.Add(right);
        return ReduceLogicalUnion(members);
    }

    // A literal-typed operand written as a constant (`1`, `-1`, `+1`, `(2)`), not a declared literal-typed variable or member.
    private static bool IsFreshLiteralOperand(BoundNode node) =>
        node.Type is TsLiteralType &&
        node is not (BoundVariableExpression or BoundMemberAccessExpression or BoundIndexExpression or BoundCallExpression);

    private static bool HasLiteralMember(TsType? type) => type switch
    {
        TsLiteralType => true,
        TsUnionType union => union.Types.Any(HasLiteralMember),
        TsNullableType nullable => HasLiteralMember(nullable.ElementType),
        _ => false
    };

    private static bool IsFalsyLiteral(TsLiteralType literal) => literal.Value switch
    {
        bool b => !b,
        string s => s.Length == 0,
        null => true,
        double d => d == 0 || double.IsNaN(d),
        System.Numerics.BigInteger big => big.IsZero,
        IConvertible c => Convert.ToDouble(c, System.Globalization.CultureInfo.InvariantCulture) == 0,
        _ => false
    };

    // The part of `type` that survives (`||`: is truthy) or can short-circuit (`&&`: may be falsy).
    // A `T?` source contributes its null as `new TsNullableType(TsType.Never)`: the engine's nullable also means
    // "optional", so ReduceLogicalUnion drops that null when `undefined` is present (see there).
    private static IEnumerable<TsType> LogicalLeftMembers(TsType type, bool isOr)
    {
        switch (type)
        {
            case TsNeverType:
                yield break;
            case TsNullableType nullable:
                if (!isOr) yield return new TsNullableType(TsType.Never);
                foreach (var member in LogicalLeftMembers(nullable.ElementType, isOr)) yield return member;
                yield break;
            case TsUnionType union:
                foreach (var part in union.Types)
                    foreach (var member in LogicalLeftMembers(part, isOr)) yield return member;
                yield break;
            case TsNullType or TsUndefinedType:
                if (!isOr) yield return type;
                yield break;
            case TsLiteralType literal:
                if (IsFalsyLiteral(literal) != isOr) yield return type;
                yield break;
            case TsPrimitiveType { Name: "void" }:
                if (!isOr) yield return type;
                yield break;
            case TsPrimitiveType { Name: "bool" }:
                yield return new TsLiteralType(isOr, TsType.Bool);
                yield break;
            case TsPrimitiveType { Name: "string" }:
                yield return isOr ? type : new TsLiteralType("", TsType.String);
                yield break;
            case TsPrimitiveType or TsEnumType or TsTypeParameter or TsUnknownType:
                yield return type; // numbers may be 0/NaN: no literal 0 type, so the declared type stays
                yield break;
            default: // objects, arrays, functions, classes: always truthy
                if (isOr) yield return type;
                yield break;
        }
    }

    private static bool IsPlainNumberClass(TsType t) =>
        t is TsPrimitiveType { IsNumericType: true } && !IsBigIntClass(t) && t != TsType.Decimal;

    private static TsType ReduceLogicalUnion(List<TsType> raw)
    {
        var flat = new List<TsType>();
        bool nullFromNullable = false;
        void Add(TsType t)
        {
            switch (t)
            {
                case TsUnionType u: foreach (var m in u.Types) Add(m); break;
                case TsNullableType n: Add(n.ElementType); nullFromNullable = true; break;
                case TsNeverType: break;
                default: flat.Add(t); break;
            }
        }
        foreach (var t in raw) Add(t);
        if (flat.Any(t => t is TsUnknownType)) return TsType.Unknown;
        // `T?` is also the engine's "optional" (`o.s` of `s?: string`): with `undefined` already in the result its
        // null would only make `o && o.s` unassignable to `string | undefined`, so it is not materialised.
        if (nullFromNullable && !flat.Any(t => t is TsUndefinedType))
            flat.Add(TsType.Null);

        TsType? number = null;
        foreach (var t in flat.Where(IsPlainNumberClass))
            number = number == null ? t : WiderNumeric(number, t);
        bool hasNumberPrim = number != null;
        if (hasNumberPrim)
            foreach (var l in flat.OfType<TsLiteralType>().Where(l => IsPlainNumberClass(l.BaseType)))
                number = WiderNumeric(number!, l.BaseType);

        var result = new List<TsType>();
        bool numberPlaced = false;
        foreach (var t in flat)
        {
            TsType item = t;
            if (hasNumberPrim && (IsPlainNumberClass(t) || t is TsLiteralType { BaseType: var b } && IsPlainNumberClass(b)))
            {
                if (numberPlaced) continue;
                numberPlaced = true;
                item = number!;
            }
            else if (t is TsLiteralType lit && flat.Any(o => o is TsPrimitiveType && o.Equals(lit.BaseType)))
                continue; // 'x' | string is string, true | boolean is boolean
            result.Add(item);
        }
        result = DistinctTypes(result);
        // `x || []`: the fresh empty literal is any[], absorbed by a concrete array member.
        if (result.Any(t => t is TsArrayType { ElementType: not TsAnyType }))
            result.RemoveAll(t => t is TsArrayType { ElementType: TsAnyType });
        if (result.Any(t => t is TsLiteralType { Value: true }) && result.Any(t => t is TsLiteralType { Value: false }))
            result = DistinctTypes(result.Where(t => t is not TsLiteralType { BaseType: var bb } || !bb.Equals(TsType.Bool)).Append(TsType.Bool).ToList());

        if (result.Count == 0) return TsType.Never;
        if (result.Count == 1) return result[0];
        // `T | null` keeps the engine's nullable form.
        if (result.Count == 2 && result.Count(t => t is TsNullType) == 1 &&
            result.First(t => t is not TsNullType) is { } core && core is not TsUndefinedType)
            return new TsNullableType(core);
        return new TsUnionType(result);
    }

    // Mixed numeric operands take the wider side (int32 literal + number
    // variable computes as number, matching TypeScript arithmetic).
    public static TsType WiderNumeric(TsType left, TsType right)
    {
        if (left.Equals(right)) return left;
        int leftRank = NumericRank(left);
        int rightRank = NumericRank(right);
        return leftRank >= rightRank ? left : right;
    }

    private static int NumericRank(TsType type) => type.Name switch
    {
        "decimal" => 8,
        "float64" or "number" => 7,
        "float32" => 6,
        "bigint" => 5,
        "uint64" => 5,
        "int64" => 4,
        "uint32" => 3,
        "int32" => 2,
        "int16" or "uint16" => 1,
        _ => 0
    };

    // RT-27: `/` and `%` yield number, so storing them in an integer type needs an explicit truncation.
    // `(a / b) | 0`, `x >> 0`, `~~x` are typed `number` (JS: the following arithmetic must not wrap at 32 bits) but their
    // value is already a ToInt32-normalised int32, so they are accepted by int32/int64 targets. `as int32/int64` casts
    // already carry the integer type.
    private static bool IsToInt32Normalized(BoundNode value, TsType target)
    {
        if (target != TsType.Int32 && target != TsType.Int64) return false;
        if (value.Type is not TsPrimitiveType { Name: "number" or "float64" }) return false;
        return value switch
        {
            BoundBinaryExpression { Operator: TokenKind.Ampersand or TokenKind.Pipe or TokenKind.Caret
                or TokenKind.ShiftLeft or TokenKind.ShiftRight } => true,
            BoundUnaryExpression { Operator: TokenKind.Tilde } => true,
            _ => false
        };
    }

    private static string IntegerHint(BoundNode value, TsType target) =>
        IsIntegerClass(target) && value.Type is TsPrimitiveType { Name: "number" or "float64" } &&
        value is BoundBinaryExpression { Operator: TokenKind.Slash or TokenKind.Percent }
            ? (target == TsType.Int32 || target == TsType.Int64
                ? $". '/' and '%' produce a JS number: truncate with '(a / b) | 0' or '(a / b) as {target}', or declare the target as number"
                : ". '/' and '%' produce a JS number: declare the target as number")
            : "";

    internal static bool IsIntegerClass(TsType t) =>
        (t is TsLiteralType l ? l.BaseType : t) is TsPrimitiveType { Name: "int8" or "uint8" or "int16" or "uint16" or "int32" or "uint32" or "int64" };

    private static bool IsBigIntClass(TsType t) =>
        (t is TsLiteralType l ? l.BaseType : t) is TsPrimitiveType { Name: "bigint" or "uint64" };

    private static bool UnionHasBigIntClass(TsType t) => t switch
    {
        TsUnionType u => u.Types.Any(m => IsBigIntClass(m) || UnionHasBigIntClass(m)),
        TsNullableType n => IsBigIntClass(n.ElementType) || UnionHasBigIntClass(n.ElementType),
        _ => false
    };

    private static TsType InferUnaryResultType(TsType operand, TokenKind op)
    {
        return op switch
        {
            TokenKind.Minus when UnionHasBigIntClass(operand) => operand,
            TokenKind.Bang => TsType.Bool,
            TokenKind.Minus when IsBigIntClass(operand) => TsType.BigInt,
            TokenKind.Tilde when IsBigIntClass(operand) && !(operand is TsPrimitiveType { Name: "uint64" }) => TsType.BigInt,
            TokenKind.Minus or TokenKind.Plus when operand.IsNumeric => operand,
            _ => operand
        };
    }
}
