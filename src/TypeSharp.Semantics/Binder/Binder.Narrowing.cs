using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;
using TypeSharp.Syntax.SyntaxTree;

namespace TypeSharp.Semantics.Binder;

// RT-10: flow narrowing support (symbol and member-path keys, silent probes,
// typeof narrowing, declared-type storage and invalidation). The condition and
// statement walkers live in Binder.cs next to the binders that call them.
public sealed partial class Binder
{
    [Flags]
    private enum NullishKinds
    {
        Null = 1,
        Undefined = 2,
        Both = 3
    }

    // What a narrowed symbol was before its first narrowing, how deep in the
    // function nesting the current narrowing was made, and how many times the
    // symbol was written (a write inside a narrowing region kills it).
    private readonly record struct SymbolNarrowSave(Symbol Symbol, TsType Type, int? Depth, int Kills);

    private readonly Dictionary<Symbol, TsType> _declaredOfNarrowed = new();
    private readonly Dictionary<Symbol, int> _symbolNarrowDepth = new();
    private readonly Dictionary<Symbol, int> _symbolKills = new();
    private readonly Dictionary<TsClassType, object> _thisRoots = new(ReferenceEqualityComparer.Instance);

    private SymbolNarrowSave NarrowSymbol(Symbol symbol, TsType type)
    {
        int? depth = _symbolNarrowDepth.TryGetValue(symbol, out var existingDepth) ? existingDepth : null;
        var save = new SymbolNarrowSave(symbol, symbol.Type, depth, _symbolKills.GetValueOrDefault(symbol));
        _declaredOfNarrowed.TryAdd(symbol, symbol.Type);
        symbol.Type = type;
        if (type.Equals(_declaredOfNarrowed[symbol]))
            _symbolNarrowDepth.Remove(symbol);
        else
            _symbolNarrowDepth[symbol] = _functionDepth;
        return save;
    }

    private void RestoreSymbol(SymbolNarrowSave save)
    {
        var symbol = save.Symbol;
        if (_symbolKills.GetValueOrDefault(symbol) != save.Kills)
        {
            // Written inside the region: whatever was known before is stale.
            symbol.Type = _declaredOfNarrowed[symbol];
            _symbolNarrowDepth.Remove(symbol);
            return;
        }

        symbol.Type = save.Type;
        if (save.Depth is { } depth)
            _symbolNarrowDepth[symbol] = depth;
        else
            _symbolNarrowDepth.Remove(symbol);
    }

    // Probing a condition binds sub-expressions a second time; diagnostics from
    // that second bind would duplicate the ones the real bind reports.
    private T BindSilently<T>(Func<T> bind)
    {
        var count = _diagnostics.All.Count;
        try
        {
            return bind();
        }
        finally
        {
            _diagnostics.TruncateTo(count);
        }
    }

    private object ThisRootFor(TsClassType? classType)
    {
        if (classType == null)
            return TopLevelThisRoot;
        if (!_thisRoots.TryGetValue(classType, out var root))
            _thisRoots[classType] = root = new object();
        return root;
    }

    // `a.b.c`, `this.x`, `x!.y` -> (root symbol or class-of-this, "b.c"). A root
    // alone gives an empty path. Optional links are only accepted when reading.
    private NarrowKey? GetMemberAccessPath(ExpressionSyntax expression, bool allowOptional = false)
    {
        var members = new List<string>();
        while (true)
        {
            switch (expression)
            {
                case MemberAccessExpressionSyntax member:
                    if (member.IsNullConditional && !allowOptional)
                        return null;
                    members.Add(member.MemberName);
                    expression = member.Object;
                    continue;
                case NonNullAssertionSyntax nonNull:
                    expression = nonNull.Expression;
                    continue;
                case IdentifierExpressionSyntax identifier:
                    var symbol = _symbolTable.Lookup(identifier.Name);
                    if (symbol == null)
                        return null;
                    members.Reverse();
                    return new NarrowKey(symbol, string.Join('.', members));
                case ThisExpressionSyntax:
                    members.Reverse();
                    return new NarrowKey(ThisRootFor(_currentClassType), string.Join('.', members));
                default:
                    return null;
            }
        }
    }

    // ---- invalidation -----------------------------------------------------

    // `x = v`, `x ||= v`, `this.a.b = v`, `[this.a] = xs`, `delete a.b`: after the
    // write nothing is known about that path, any path below it, or (for a bare
    // variable) any path rooted at it. `++`/`--` and arithmetic compound
    // assignments keep a value non-null, so they are not writes here.
    // Calls never invalidate member paths (same as TypeScript); aliases are not tracked.
    private static IEnumerable<ExpressionSyntax> EnumerateWriteTargets(SyntaxNode node)
    {
        switch (node)
        {
            case AssignmentExpressionSyntax
            {
                OperatorToken.Kind: TokenKind.Equals or TokenKind.AmpersandAmpersandEquals or
                    TokenKind.PipePipeEquals or TokenKind.QuestionQuestionEquals
            } assignment:
                foreach (var target in PatternTargets(assignment.Target))
                    yield return target;
                break;
            case DeleteExpressionSyntax delete:
                yield return delete.Operand;
                break;
        }

        foreach (var child in node.GetChildren())
        foreach (var target in EnumerateWriteTargets(child))
            yield return target;
    }

    private static IEnumerable<ExpressionSyntax> PatternTargets(ExpressionSyntax target)
    {
        if (target is not (ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax))
        {
            yield return target;
            yield break;
        }

        foreach (var child in target.GetChildren())
        {
            if (child is IdentifierExpressionSyntax or MemberAccessExpressionSyntax)
                yield return (ExpressionSyntax)child;
            else if (child is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax)
                foreach (var nested in PatternTargets((ExpressionSyntax)child))
                    yield return nested;
            else
                foreach (var nested in PatternLeaves(child))
                    yield return nested;
        }
    }

    private static IEnumerable<ExpressionSyntax> PatternLeaves(SyntaxNode node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is IdentifierExpressionSyntax or MemberAccessExpressionSyntax)
                yield return (ExpressionSyntax)child;
            else if (child is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax)
                foreach (var nested in PatternTargets((ExpressionSyntax)child))
                    yield return nested;
            else
                foreach (var nested in PatternLeaves(child))
                    yield return nested;
        }
    }

    private void KillWritten(SyntaxNode target)
    {
        if (target is ExpressionSyntax expression && GetMemberAccessPath(expression, allowOptional: true) is { } key)
            KillKey(key);
    }

    private void KillWrittenIn(params SyntaxNode?[] nodes)
    {
        foreach (var node in nodes)
        {
            if (node == null)
                continue;
            foreach (var target in EnumerateWriteTargets(node))
                KillWritten(target);
        }
    }

    private static bool KillCovers(NarrowKey written, NarrowKey narrowed) =>
        Equals(written.Root, narrowed.Root) &&
        (written.Path.Length == 0 || narrowed.Path == written.Path ||
         narrowed.Path.StartsWith(written.Path + ".", StringComparison.Ordinal));

    private void KillKey(NarrowKey written)
    {
        if (written.Path.Length == 0 && written.Root is Symbol symbol)
            KillSymbol(symbol);

        foreach (var scope in _memberAccessNarrowingScopes)
        {
            foreach (var key in scope.Keys.Where(k => KillCovers(written, k)).ToList())
                scope.Remove(key);
        }
    }

    private void KillSymbol(Symbol symbol)
    {
        _symbolKills[symbol] = _symbolKills.GetValueOrDefault(symbol) + 1;
        if (_declaredOfNarrowed.TryGetValue(symbol, out var declared))
        {
            symbol.Type = declared;
            _symbolNarrowDepth.Remove(symbol);
        }
    }

    // A condition that writes what it tests (`(x = f()) !== null`, `a && (a = b)`)
    // proves nothing about the value afterwards.
    private List<NullCheckNarrowing> DropNarrowingsWrittenIn(List<NullCheckNarrowing> narrowings, SyntaxNode scope)
    {
        if (narrowings.Count == 0)
            return narrowings;
        var written = new List<NarrowKey>();
        foreach (var target in EnumerateWriteTargets(scope))
            if (GetMemberAccessPath(target, allowOptional: true) is { } key)
                written.Add(key);
        if (written.Count == 0)
            return narrowings;

        return narrowings.Where(n =>
            n.Symbol != null
                ? !written.Any(w => w.Path.Length == 0 && ReferenceEquals(w.Root, n.Symbol))
                : n.AccessPath is not { } narrowed || !written.Any(w => KillCovers(w, narrowed))).ToList();
    }

    // ---- function barrier ---------------------------------------------------

    // A function body runs at an unknown time. Narrowings of member paths are
    // hidden by their recorded function depth. Narrowings of a variable that is
    // assigned anywhere (a `let`, or a parameter written somewhere) are undone
    // for the body; `const` locals and never-reassigned variables keep theirs.
    private readonly Stack<List<SymbolNarrowSave>> _barrierSaves = new();

    private void EnterNarrowingBarrier()
    {
        var saves = new List<SymbolNarrowSave>();
        foreach (var symbol in _symbolNarrowDepth.Keys.ToList())
        {
            if (symbol is LocalSymbol { IsConst: true } || !IsReassigned(symbol))
                continue;
            saves.Add(NarrowSymbol(symbol, _declaredOfNarrowed[symbol]));
        }

        _barrierSaves.Push(saves);
    }

    private void ExitNarrowingBarrier()
    {
        if (_barrierSaves.Count == 0)
            return;
        var saves = _barrierSaves.Pop();
        for (int i = saves.Count - 1; i >= 0; i--)
            RestoreSymbol(saves[i]);
    }

    private SourceFileSyntax? _narrowingSource;
    private readonly Dictionary<SyntaxNode, HashSet<string>> _writtenNames = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Symbol, bool> _reassigned = new();

    private void SetNarrowingSource(SourceFileSyntax source)
    {
        _narrowingSource = source;
        _writtenNames.Clear();
        _reassigned.Clear();
    }

    private bool IsReassigned(Symbol symbol)
    {
        if (_reassigned.TryGetValue(symbol, out var known))
            return known;
        return _reassigned[symbol] = ComputeReassigned(symbol);
    }

    private bool ComputeReassigned(Symbol symbol)
    {
        var source = _narrowingSource;
        if (source == null || symbol.Location.Start.Source != source.Range.Start.Source)
            return true;
        var scope = InnermostFunction(source, symbol.Location.Start.Offset);
        if (!_writtenNames.TryGetValue(scope, out var names))
        {
            names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var target in EnumerateWriteTargets(scope))
                if (target is IdentifierExpressionSyntax identifier)
                    names.Add(identifier.Name);
            _writtenNames[scope] = names;
        }

        return names.Contains(symbol.Name);
    }

    private static SyntaxNode InnermostFunction(SyntaxNode root, int offset)
    {
        var best = root;
        foreach (var child in root.GetChildren())
        {
            if (child.Range.Start.Offset > offset || child.Range.End.Offset < offset)
                continue;
            var inner = InnermostFunction(child, offset);
            if (!ReferenceEquals(inner, child) || child is FunctionDeclarationSyntax or LambdaExpressionSyntax or
                    MethodDeclarationSyntax or AccessorDeclarationSyntax or ConstructorDeclarationSyntax)
                return inner;
        }

        return best;
    }

    private static NullishKinds ComparisonNullishKinds(BinaryExpressionSyntax binary)
    {
        if (binary.OperatorToken.Kind is TokenKind.DoubleEquals or TokenKind.NotEquals)
            return NullishKinds.Both;
        var literal = IsNullishLiteral(binary.Right) ? binary.Right : binary.Left;
        return literal is LiteralExpressionSyntax ? NullishKinds.Null : NullishKinds.Undefined;
    }

    // The nullish members of `type` that a comparison of the given kind selects.
    private static TsType NullishPart(TsType type, NullishKinds kinds)
    {
        if (type is TsUnionType union)
        {
            var picked = union.Types.Where(t =>
                t is TsNullType && (kinds & NullishKinds.Null) != 0 ||
                t is TsUndefinedType && (kinds & NullishKinds.Undefined) != 0).ToList();
            if (picked.Count > 0)
                return NormalizeUnion(picked);
        }

        return TsType.Null;
    }

    // ---- instanceof -----------------------------------------------------

    // `x instanceof C`: the true branch sees `x` as the class C (or, for a union, the members that
    // are C or derive from it); the false branch drops the union members that are C or derive from
    // it. `any` and `unknown` keep their type on the false branch.
    private NullCheckNarrowing? TryGetInstanceofNarrowing(ExpressionSyntax condition)
    {
        if (condition is not BinaryExpressionSyntax { OperatorToken.Kind: TokenKind.InstanceofKeyword } binary)
            return null;
        Symbol? symbol = null;
        NarrowKey? key = null;
        TsType original;
        if (binary.Left is IdentifierExpressionSyntax identifier)
        {
            symbol = _symbolTable.Lookup(identifier.Name);
            if (symbol is not (LocalSymbol or ParameterSymbol))
                return null;
            original = symbol.Type;
        }
        else if (binary.Left is MemberAccessExpressionSyntax member && GetMemberAccessPath(member) is { } memberKey)
        {
            key = memberKey;
            original = BindSilently(() => BindExpression(member).Type);
        }
        else
        {
            return null;
        }

        var target = BindSilently(() => InstanceofTargetType(binary.Right));
        if (target == null)
            return null;

        // RT-54: a generic class target (`x instanceof G`) tests the class, not the type arguments: it matches
        // the instantiations `G<number>` of the union and narrows `any` to `G<any>`.
        TsType narrowedTarget = target.TypeParameters.Count == 0
            ? target
            : new TsGenericType(target, target.TypeParameters.Select(_ => (TsType)TsType.Any).ToList());
        bool Matches(TsType candidate) =>
            candidate is TsClassType candidateClass && candidateClass.IsAssignableTo(target) ||
            candidate is TsGenericType { Definition: TsClassType generic } && generic.IsAssignableTo(target);
        if (original is TsAnyType or TsUnknownType)
            return new NullCheckNarrowing(symbol, key, original, narrowedTarget, original);

        var members = original is TsUnionType union ? union.Types.ToList() : new List<TsType> { original };
        var matching = members.Where(Matches).ToList();
        if (matching.Count == 0)
        {
            // A wider class (or interface) narrows to the tested subclass when that is a real subtype.
            if (members.Any(m => m is TsClassType declared && target.IsAssignableTo(declared)))
                return new NullCheckNarrowing(symbol, key, original, narrowedTarget, original);
            return null;
        }
        var rest = members.Where(m => !Matches(m)).ToList();
        if (rest.Count == 0)
            return null;
        return new NullCheckNarrowing(symbol, key, original, NormalizeUnion(matching), NormalizeUnion(rest));
    }

    private TsClassType? InstanceofTargetType(ExpressionSyntax right)
    {
        if (right is not IdentifierExpressionSyntax name)
            return null;
        var symbol = _symbolTable.Lookup(name.Name);
        if (symbol is LocalSymbol { IsConst: true, ClassValue: { } classValue })
            symbol = classValue;
        if (symbol is ClassSymbol declared && IsUserClassSymbol(declared))
            return declared.ClassType;
        if (symbol == null && IsBuiltinErrorName(name.Name) && !_classTypes.ContainsKey(name.Name) &&
            !_interfaceTypes.ContainsKey(name.Name) && !_enumTypes.ContainsKey(name.Name) &&
            !_typeAliases.ContainsKey(name.Name) && LookupTypeParameter(name.Name) == null)
            return BuiltinErrorType(name.Name);
        return null;
    }

    // ---- typeof ---------------------------------------------------------

    private NullCheckNarrowing? TryGetTypeofNarrowing(ExpressionSyntax condition)
    {
        if (condition is not BinaryExpressionSyntax binary)
            return null;
        bool equal = binary.OperatorToken.Kind is TokenKind.DoubleEquals or TokenKind.TripleEquals;
        bool notEqual = binary.OperatorToken.Kind is TokenKind.NotEquals or TokenKind.StrictNotEquals;
        if (!equal && !notEqual)
            return null;

        TypeofExpressionSyntax? typeofExpression;
        ExpressionSyntax literalSide;
        if (binary.Left is TypeofExpressionSyntax leftTypeof)
        {
            typeofExpression = leftTypeof;
            literalSide = binary.Right;
        }
        else if (binary.Right is TypeofExpressionSyntax rightTypeof)
        {
            typeofExpression = rightTypeof;
            literalSide = binary.Left;
        }
        else
        {
            return null;
        }

        if (literalSide is not LiteralExpressionSyntax { Token: { Kind: TokenKind.StringLiteral, Value: string kind } })
            return null;

        Symbol? symbol = null;
        NarrowKey? key = null;
        TsType original;
        if (typeofExpression.Operand is IdentifierExpressionSyntax identifier)
        {
            symbol = _symbolTable.Lookup(identifier.Name);
            if (symbol is not (LocalSymbol or ParameterSymbol))
                return null;
            original = symbol.Type;
        }
        else if (typeofExpression.Operand is MemberAccessExpressionSyntax member &&
                 GetMemberAccessPath(member) is { } memberKey)
        {
            key = memberKey;
            original = BindSilently(() => BindExpression(member).Type);
        }
        else
        {
            return null;
        }

        if (original is TsUnknownType)
        {
            TsType? tested = kind switch
            {
                "string" => TsType.String,
                "number" => TsType.Number,
                "boolean" => TsType.Bool,
                "bigint" => TsType.BigInt,
                "undefined" => TsType.Undefined,
                _ => null
            };
            if (tested == null)
                return null;
            return equal
                ? new NullCheckNarrowing(symbol, key, original, tested, original)
                : new NullCheckNarrowing(symbol, key, original, original, tested);
        }

        var members = FlattenForTypeof(original);
        if (members == null)
            return null;

        var matching = new List<TsType>();
        var rest = new List<TsType>();
        foreach (var candidate in members)
        {
            // A type parameter inside a union (`number | T`) is what the other members are not: a value that passes
            // `typeof x === "number"` is a number (or a `T & number`), so the parameter stays only on the other side.
            if (candidate is TsTypeParameter)
            {
                rest.Add(candidate);
                continue;
            }

            var kinds = TypeofKind(candidate);
            if (kinds == null)
            {
                matching.Add(candidate);
                rest.Add(candidate);
                continue;
            }

            if (kinds == kind)
                matching.Add(candidate);
            else
                rest.Add(candidate);
        }

        // A union that holds a type parameter (`0 | T`, `int32 | T`) is only narrowed when every matching member is the
        // widest representation of its kind. A value that passes `typeof x === "number"` may be `0`, but it may also be
        // any double carried by `T` (tsc keeps `0 | (T & number)`); typing the branch as the int32 literal `0` would pick
        // int32 comparison and arithmetic for it and silently truncate. Without a narrowing the value stays `0 | T` and
        // the dynamic paths are used, which is what the engine did before typeof looked inside such unions.
        if (members.Any(m => m is TsTypeParameter) && matching.Any(IsWidthSpecificForTypeof))
            return null;

        if (matching.Count == 0 || rest.Count == 0)
            return null;

        var matchingType = NormalizeUnion(matching);
        var restType = NormalizeUnion(rest);
        if (matchingType.Equals(original) && restType.Equals(original))
            return null;

        return equal
            ? new NullCheckNarrowing(symbol, key, original, matchingType, restType)
            : new NullCheckNarrowing(symbol, key, original, restType, matchingType);
    }

    // ---- Array.isArray (RT-144) ----------------------------------------------

    // `Array.isArray(x)` is a type guard `x is any[]`. On `unknown` (and `unknown?`) the true branch is `any[]` (the false
    // branch keeps the original type). On a union the true branch keeps the members that can be an array and the false branch the members that
    // cannot be one (tsc: the constituents assignable to `any[]` / not assignable). A readonly array and an object type
    // that `any[]` could satisfy structurally stay on both sides. `any`, a bare type parameter and a type without
    // members on either side are left alone. The call must resolve to the built-in `Array` (a shadowing local is not it).
    private NullCheckNarrowing? TryGetIsArrayNarrowing(ExpressionSyntax condition)
    {
        if (condition is not CallExpressionSyntax
            {
                Callee: MemberAccessExpressionSyntax { MemberName: "isArray", Object: IdentifierExpressionSyntax { Name: "Array" } },
                IsNullConditional: false,
                Arguments.Count: 1
            } call ||
            !ReferenceEquals(_symbolTable.Lookup("Array"), _builtinArrayNamespace))
        {
            return null;
        }

        Symbol? symbol = null;
        NarrowKey? key = null;
        TsType original;
        if (call.Arguments[0] is IdentifierExpressionSyntax identifier)
        {
            symbol = _symbolTable.Lookup(identifier.Name);
            if (symbol is not (LocalSymbol or ParameterSymbol))
                return null;
            original = symbol.Type;
        }
        else if (call.Arguments[0] is MemberAccessExpressionSyntax member &&
                 GetMemberAccessPath(member) is { } memberKey)
        {
            key = memberKey;
            original = BindSilently(() => BindExpression(member).Type);
        }
        else
        {
            return null;
        }

        // `unknown` and `unknown?` (a `Map<string, unknown>.get(k)` or an optional `unknown` property: tsc absorbs the
        // nullish part into `unknown`) narrow to `any[]` on the true branch and stay as they were on the false branch.
        if (original is TsUnknownType or TsNullableType { ElementType: TsUnknownType })
            return new NullCheckNarrowing(symbol, key, original, new TsArrayType(TsType.Any), original);

        var members = FlattenForTypeof(original);
        if (members == null)
            return null;

        var matching = new List<TsType>();
        var rest = new List<TsType>();
        foreach (var candidate in members)
        {
            switch (ArrayGuardKind(candidate))
            {
                case ArrayGuard.Array:
                    matching.Add(candidate);
                    break;
                case ArrayGuard.NotArray:
                    rest.Add(candidate);
                    break;
                default:
                    matching.Add(candidate);
                    rest.Add(candidate);
                    break;
            }
        }

        // A bare type parameter (`T | T[]`) is what the array is not: it stays on the false side only.
        if (matching.Count == 0 || rest.Count == 0 ||
            members.Any(m => m is TsTypeParameter) && matching.Any(m => m is not TsArrayType and not TsTupleType))
        {
            return null;
        }

        var matchingType = NormalizeUnion(matching);
        var restType = NormalizeUnion(rest);
        if (matchingType.Equals(original) && restType.Equals(original))
            return null;
        return new NullCheckNarrowing(symbol, key, original, matchingType, restType);
    }

    private enum ArrayGuard { Array, NotArray, Either }

    private ArrayGuard ArrayGuardKind(TsType type)
    {
        switch (type)
        {
            case TsArrayType { IsReadonly: false } or TsTupleType:
                return ArrayGuard.Array;
            case TsTypeParameter:
                return ArrayGuard.NotArray;
            case TsPrimitiveType or TsLiteralType or TsNullType or TsUndefinedType or TsFunctionType or TsMapType or
                TsSetType or TsPromiseType or TsEnumType or TsSymbolType:
                return ArrayGuard.NotArray;
            case TsGenericType generic:
                return ArrayGuardKind(generic.Definition);
            // `any[]` has no string index signature: a `Record<string, V>` is never an array unless V is `any`.
            case TsRecordType { AcceptsStringKeys: true, ValueType: not TsAnyType }:
                return ArrayGuard.NotArray;
            case TsClassType or TsInterfaceType:
                return RequiresNonArrayMember(type) ? ArrayGuard.NotArray : ArrayGuard.Either;
            default:
                return ArrayGuard.Either;
        }
    }

    // An object type needs a member `any[]` does not have: `any[]` is then not assignable to it, so it is never an array.
    private bool RequiresNonArrayMember(TsType type)
    {
        bool Required(TsType memberType) => memberType is not (TsNullableType or TsUndefinedType) &&
            !(memberType is TsUnionType union && union.Types.Any(t => t is TsUndefinedType));
        bool NotArrayMember(string name) => !IsArrayMemberName(name);
        switch (type)
        {
            case TsClassType cls:
                for (var current = cls; current != null; current = current.BaseType)
                {
                    if (current.Fields.Values.Any(f => !f.IsStatic && NotArrayMember(f.Name) && Required(f.Type)) ||
                        current.Properties.Values.Any(p => !p.IsStatic && NotArrayMember(p.Name) && Required(p.Type)) ||
                        current.Methods.Values.Any(m => !m.IsStatic && NotArrayMember(m.Name) && !m.IsOptionalSignature))
                        return true;
                }
                return false;
            case TsInterfaceType iface:
                foreach (var (declaring, _) in iface.Bases())
                {
                    if (declaring.Properties.Values.Any(p => NotArrayMember(p.Name) && Required(p.Type)) ||
                        declaring.Methods.Values.Any(m => NotArrayMember(m.Name) && !m.IsOptionalSignature))
                        return true;
                }
                return false;
            default:
                return false;
        }
    }

    // A member `any[]` has: the one table the binder resolves array members from (BindArrayMember), never a second list.
    private bool IsArrayMemberName(string name) => BindArrayMember(new TsArrayType(TsType.Any), name, default) != null;

    // Types whose static representation is narrower than the JS value of the same typeof kind (int32 / int64 numbers and
    // literal types), so a value that merely passes the typeof test may not fit them.
    private static bool IsWidthSpecificForTypeof(TsType type) => type switch
    {
        TsLiteralType => true,
        TsPrimitiveType { IsNumericType: true, Name: not ("float64" or "number") } => true,
        _ => false
    };

    // Members of the type as typeof sees them; null when the type is opaque.
    private static List<TsType>? FlattenForTypeof(TsType type)
    {
        switch (type)
        {
            case TsAnyType or TsUnknownType or TsTypeParameter or TsNeverType:
                return null;
            case TsUnionType union:
                var result = new List<TsType>();
                foreach (var member in union.Types)
                {
                    if (member is TsTypeParameter)
                    {
                        result.Add(member);
                        continue;
                    }

                    var inner = FlattenForTypeof(member);
                    if (inner == null)
                        return null;
                    result.AddRange(inner);
                }
                return result;
            case TsNullableType nullable:
                var element = FlattenForTypeof(nullable.ElementType);
                if (element == null)
                    return null;
                element.Add(TsType.Null);
                element.Add(TsType.Undefined);
                return element;
            default:
                return new List<TsType> { type };
        }
    }

    private static string? TypeofKind(TsType type) => type switch
    {
        TsLiteralType literal => TypeofKind(literal.BaseType),
        TsPrimitiveType { Name: "string" } => "string",
        TsPrimitiveType { Name: "bool" } => "boolean",
        TsPrimitiveType { Name: "bigint" } => "bigint",
        TsPrimitiveType { Name: "void" } => "undefined",
        TsPrimitiveType { IsNumericType: true } => "number",
        TsNullType => "object",
        TsUndefinedType => "undefined",
        TsFunctionType => "function",
        TsClassType or TsInterfaceType or TsArrayType or TsTupleType or TsMapType or TsSetType or
            TsPromiseType or TsRecordType or TsGenericType => "object",
        _ => null
    };
}
