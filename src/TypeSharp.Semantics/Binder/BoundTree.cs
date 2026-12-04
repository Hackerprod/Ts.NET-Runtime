using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TypeSharp.IR")]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TypeSharp.Hosting")]

namespace TypeSharp.Semantics.Binder;

// A compiler-only declaration/allocation pair, never a public type or wire tag.
internal sealed class OrdinaryErrorConstruction(string key, BoundClassDeclaration owner,
    BoundConstructorDeclaration constructor, BoundCallExpression initializer)
{
    private const string Prefix = "\u0001TSNET.GC15/";
    private const string ConstructorSuffix = "::.ctor";
    internal string Key { get; } = key;
    internal string ConstructorName => Key + ConstructorSuffix;
    internal BoundClassDeclaration Owner { get; } = owner;
    internal BoundConstructorDeclaration Constructor { get; } = constructor;
    internal BoundCallExpression Initializer { get; } = initializer;

    internal static string? Digest(string? moduleId)
    {
        if (string.IsNullOrEmpty(moduleId) || moduleId.Length > 4096)
            return null;
        try
        {
            var encoding = new System.Text.UTF8Encoding(false, true);
            if (encoding.GetByteCount(moduleId) > 4096)
                return null;
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(encoding.GetBytes(moduleId))).ToLowerInvariant();
        }
        catch (System.Text.EncoderFallbackException)
        {
            return null;
        }
    }

    internal static string KeyFor(string digest, int ordinal)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        return Prefix + digest + "/" + ordinal.ToString("x8", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static bool IsPrivateConstructor(string name)
    {
        if (name.Length != Prefix.Length + 64 + 1 + 8 + ConstructorSuffix.Length ||
            !name.StartsWith(Prefix, StringComparison.Ordinal) ||
            name[Prefix.Length + 64] != '/' ||
            !name.EndsWith(ConstructorSuffix, StringComparison.Ordinal))
            return false;
        return IsHex(name.AsSpan(Prefix.Length, 64)) && IsHex(name.AsSpan(Prefix.Length + 65, 8));

        static bool IsHex(ReadOnlySpan<char> value)
        {
            foreach (char c in value)
                if (c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                    return false;
            return true;
        }
    }
}

internal enum NumberOrigin { None, CallNumber, ParseInt, ParseFloat, LoadNumber }

public class BoundNode
{
    public BoundNodeKind Kind { get; }
    public TsType Type { get; }

    public BoundNode(BoundNodeKind kind, TsType type)
    {
        Kind = kind;
        Type = type;
    }
}

public enum BoundNodeKind
{
    LiteralExpression,
    VariableExpression,
    BinaryExpression,
    UnaryExpression,
    CallExpression,
    MemberAccessExpression,
    AssignmentExpression,
    DestructuringAssignmentExpression,
    ConditionalExpression,
    NewExpression,
    ThisExpression,
    SuperExpression,
    AwaitExpression,
    ArrayLiteralExpression,
    ObjectLiteralExpression,
    IndexExpression,
    ObjectProperty,
    LambdaExpression,
    ClassExpression,
    CastExpression,
    TypeofExpression,
    VoidExpression,
    DeleteFieldExpression,
    DeleteIndexExpression,
    DeleteNonReferenceExpression,
    SpreadExpression,
    RegexLiteralExpression,
    EnumerateKeysExpression,
    ArraySliceExpression,
    ObjectRestExpression,
    IterableValuesExpression,

    ExpressionStatement,
    ReturnStatement,
    YieldStatement,
    IfStatement,
    SwitchStatement,
    WhileStatement,
    DoWhileStatement,
    LabelledStatement,
    ForStatement,
    BreakStatement,
    ContinueStatement,
    BlockStatement,
    VariableDeclaration,
    ThrowStatement,
    TryStatement,

    FunctionDeclaration,
    MethodDeclaration,
    AccessorDeclaration,
    ConstructorDeclaration,
    FieldInitializer,
    StaticBlock,
    ClassDeclaration,
    InterfaceDeclaration,
    EnumDeclaration,
    ImportDeclaration,
    SourceFile,
    NormalizeObjectRestKeyExpression,
    LoadObjectRestKeyExpression,
    // RT-51: comma operator.
    SequenceExpression,
    // RT-52: lazy for...of protocol step.
    IterOpExpression,
}

// Bound expressions
public sealed class BoundLiteralExpression : BoundNode
{
    internal bool IsTemplateText { get; init; }
    public object? Value { get; }
    public BoundLiteralExpression(object? value, TsType type) : base(BoundNodeKind.LiteralExpression, type)
    {
        Value = value;
    }
}

public sealed class BoundVariableExpression : BoundNode
{
    internal bool IsNativeBigIntRoot { get; init; }
    internal bool IsNativeStringRoot { get; init; }
    internal NumberOrigin NativeNumberOrigin { get; init; }
    // RT-58: non-callee read of a possibly uninitialised `let` arrow; the IR emits Tdz::<check> after the load.
    internal bool TdzRead { get; set; }
    public Symbol Symbol { get; }
    // Ciclo 10 (W, W-1): una expresión-variable puede llevar un tipo distinto
    // del de su símbolo (una referencia a función se tipa como TsFunctionType
    // mientras Symbol.Type sigue siendo el retorno).
    public BoundVariableExpression(Symbol symbol, TsType? typeOverride = null)
        : base(BoundNodeKind.VariableExpression, typeOverride ?? symbol.Type)
    {
        Symbol = symbol;
    }
}

public sealed class BoundBinaryExpression : BoundNode
{
    public BoundNode Left { get; }
    public TokenKind Operator { get; }
    public BoundNode Right { get; }

    internal bool IsOrdinarySourcePlus { get; init; }
    internal bool HasOrdinaryInReceiver { get; init; }
    internal ClassSymbol? InstanceofDeclaration { get; set; }
    // RT-12c: general (name lineage) instanceof; exactly one of the two is set by the binder.
    internal ClassSymbol? InstanceofClass { get; set; }
    internal string? InstanceofBuiltin { get; set; }

    public BoundBinaryExpression(BoundNode left, TokenKind op, BoundNode right, TsType resultType)
        : base(BoundNodeKind.BinaryExpression, resultType)
    {
        Left = left;
        Operator = op;
        Right = right;
    }
}

public sealed class BoundUnaryExpression : BoundNode
{
    public TokenKind Operator { get; }
    public BoundNode Operand { get; }
    public bool IsPrefix { get; }

    public BoundUnaryExpression(TokenKind op, BoundNode operand, bool isPrefix, TsType type)
        : base(BoundNodeKind.UnaryExpression, type)
    {
        Operator = op;
        Operand = operand;
        IsPrefix = isPrefix;
    }
}

internal sealed record TypedDotDeclaration(TsClassType Owner, object Source, string Key, bool Getter);

internal sealed class BoundTaggedReference(BoundNode receiver, BoundNode? index, string? name, bool ordinaryLane)
{
    internal BoundNode Receiver { get; } = receiver;
    internal BoundNode? Index { get; } = index;
    internal string? Name { get; } = name;
    internal bool OrdinaryLane { get; } = ordinaryLane;
    internal BoundNewExpression? Allocation { get; set; }
    internal BoundClassDeclaration? Class { get; set; }
    internal IReadOnlyList<BoundNode> Members { get; set; } = [];
    internal bool IsActive => OrdinaryLane || Members.Count != 0;
}

public sealed class BoundCallExpression : BoundNode
{
    // Same optional chain as the node below it (see OptionalChain in the syntax tree).
    internal bool ContinuesChain { get; set; }
    // `(a?.b)()`: the callee is a parenthesised optional chain; its short-circuit is a call on undefined.
    internal bool CalleeEndsChain { get; set; }
    internal OrdinaryErrorConstruction? OrdinaryErrorConstruction { get; set; }
    internal BoundTaggedReference? TaggedReference { get; set; }
    internal bool IsDirectIdentifierCall { get; init; }
    internal bool IsDirectNativeString { get; init; }
    internal bool IsNativeTextEncode { get; init; }
    internal bool IsImmediateNativePromiseResolve { get; init; }
    internal bool IsTagged { get; init; }
    internal NumberOrigin NativeNumberOrigin { get; init; }
    public bool PacksArrayFromSpread { get; internal init; }
    public BoundNode Callee { get; }
    public List<BoundNode> Arguments { get; }
    public bool IsNullConditional { get; }

    public BoundCallExpression(BoundNode callee, List<BoundNode> arguments, TsType returnType, bool isNullConditional = false)
        : base(BoundNodeKind.CallExpression, returnType)
    {
        Callee = callee;
        Arguments = arguments;
        IsNullConditional = isNullConditional;
    }
}

public sealed class BoundSpreadExpression : BoundNode
{
    public BoundNode Expression { get; }

    public BoundSpreadExpression(BoundNode expression)
        : base(BoundNodeKind.SpreadExpression, expression.Type)
    {
        Expression = expression;
    }
}

public sealed class BoundRegexLiteralExpression : BoundNode
{
    public string Pattern { get; }
    public string Flags { get; }

    public BoundRegexLiteralExpression(string pattern, string flags)
        : base(BoundNodeKind.RegexLiteralExpression, TsType.Any)
    {
        Pattern = pattern;
        Flags = flags;
    }
}

internal enum DateStaticSelector { None, Now, Parse, Utc }

public sealed class BoundMemberAccessExpression : BoundNode
{
    // Same optional chain as the node below it (see OptionalChain in the syntax tree).
    internal bool ContinuesChain { get; set; }
    internal object? ManagedMethodDefinition { get; init; }
    internal TypedDotDeclaration? TypedDotDeclaration { get; init; }
    internal bool IsNativeBigIntStatic { get; init; }
    internal bool IsNativeStringFactory { get; init; }
    internal bool IsNativeDateMutator { get; init; }
    internal bool IsNativeDateLocalReader { get; init; }
    internal DateStaticSelector NativeDateStatic { get; init; }
    internal NumberOrigin NativeNumberOrigin { get; init; }
    public BoundNode Object { get; }
    public Symbol Member { get; }
    public bool IsNullConditional { get; }

    public BoundMemberAccessExpression(BoundNode obj, Symbol member, bool isNullConditional = false, TsType? resultType = null)
        : base(BoundNodeKind.MemberAccessExpression, resultType ?? member.Type)
    {
        Object = obj;
        Member = member;
        IsNullConditional = isNullConditional;
    }
}

// An inline lambda: carries its lifted function declaration; evaluating the
// expression yields a first-class function value referring to it.
public sealed class BoundLambdaExpression : BoundNode
{
    public BoundFunctionDeclaration Function { get; }

    public BoundLambdaExpression(BoundFunctionDeclaration function, TsType type)
        : base(BoundNodeKind.LambdaExpression, type)
    {
        Function = function;
    }
}

public sealed class BoundClassExpression : BoundNode
{
    public BoundClassDeclaration Declaration { get; }

    public BoundClassExpression(BoundClassDeclaration declaration)
        : base(BoundNodeKind.ClassExpression, declaration.Symbol.Type)
    {
        Declaration = declaration;
    }
}

// `typeof expr` needing runtime inspection (dynamic operand).
public sealed class BoundTypeofExpression : BoundNode
{
    public BoundNode Operand { get; }
    public string? KnownTag { get; }

    public BoundTypeofExpression(BoundNode operand)
        : this(operand, null)
    {
    }

    public BoundTypeofExpression(BoundNode operand, string? knownTag)
        : base(BoundNodeKind.TypeofExpression, TsType.String)
    {
        Operand = operand;
        KnownTag = knownTag;
    }
}

// `void expr` — evaluates operand, discards result, yields undefined.
public sealed class BoundVoidExpression : BoundNode
{
    public BoundNode Operand { get; }

    public BoundVoidExpression(BoundNode operand)
        : base(BoundNodeKind.VoidExpression, TsType.Void)
    {
        Operand = operand;
    }
}

// `delete obj.prop` — removes a named field, returns bool.
public sealed class BoundDeleteFieldExpression : BoundNode
{
    // Same optional chain as the node below it (see OptionalChain in the syntax tree).
    internal bool ContinuesChain { get; set; }
    public BoundNode Object { get; }
    public string FieldName { get; }
    public bool IsNullConditional { get; }

    internal bool AllowOrdinaryOwnDelete { get; init; }

    public BoundDeleteFieldExpression(BoundNode obj, string fieldName, bool isNullConditional = false)
        : base(BoundNodeKind.DeleteFieldExpression, TsType.Bool)
    {
        Object = obj;
        FieldName = fieldName;
        IsNullConditional = isNullConditional;
    }
}

// `delete obj[expr]` or `delete obj?.[expr]` — removes an indexed element, returns bool.
public sealed class BoundDeleteIndexExpression : BoundNode
{
    // Same optional chain as the node below it (see OptionalChain in the syntax tree).
    internal bool ContinuesChain { get; set; }
    public bool IsMapStorage { get; init; }
    public BoundNode Object { get; }
    public BoundNode Index { get; }
    public bool IsNullConditional { get; }

    internal bool AllowOrdinaryOwnDelete { get; init; }

    public BoundDeleteIndexExpression(BoundNode obj, BoundNode index, bool isNullConditional = false)
        : base(BoundNodeKind.DeleteIndexExpression, TsType.Bool)
    {
        Object = obj;
        Index = index;
        IsNullConditional = isNullConditional;
    }
}

// `delete nonReference` — evaluates operand for side effects, returns false.
public sealed class BoundDeleteNonReferenceExpression : BoundNode
{
    public BoundNode Operand { get; }

    public BoundDeleteNonReferenceExpression(BoundNode operand)
        : base(BoundNodeKind.DeleteNonReferenceExpression, TsType.Bool)
    {
        Operand = operand;
    }
}

// `expr as T` — pure static retype; no runtime conversion is emitted.
public sealed class BoundCastExpression : BoundNode
{
    // Same optional chain as the node below it (see OptionalChain in the syntax tree).
    internal bool ContinuesChain { get; set; }
    // `(a?.b).c`: reading through a nullish parenthesised optional chain result throws a TypeError.
    internal bool RequiresNonNullish { get; init; }
    public bool CoercesToBigInt { get; init; }
    // `x as int32` / `x as int64` on a floating `number` truncates (ToInt32 / toward zero) instead of being a no-op.
    public bool TruncatesToInteger { get; init; }
    public BoundNode Operand { get; }

    public BoundCastExpression(BoundNode operand, TsType type)
        : base(BoundNodeKind.CastExpression, type)
    {
        Operand = operand;
    }
}

// `new Array(n)` / `Array(n)` — sized array construction.
public sealed class BoundArrayConstructionExpression : BoundNode
{
    public bool PacksNativeSpread { get; internal init; }
    public List<BoundNode> Arguments { get; }

    public BoundArrayConstructionExpression(List<BoundNode> arguments, TsType type)
        : base(BoundNodeKind.ArrayLiteralExpression, type)
    {
        Arguments = arguments;
    }
}

public sealed class BoundArrayLiteralExpression : BoundNode
{
    public List<BoundNode> Elements { get; }

    public BoundArrayLiteralExpression(List<BoundNode> elements, TsType type)
        : base(BoundNodeKind.ArrayLiteralExpression, type)
    {
        Elements = elements;
    }
}

public sealed class BoundAssignmentExpression : BoundNode
{
    internal bool IsSourceSimpleIndexWrite { get; init; }
    public BoundNode Target { get; }
    public BoundNode Value { get; }

    public BoundAssignmentExpression(BoundNode target, BoundNode value)
        : base(BoundNodeKind.AssignmentExpression, value.Type)
    {
        Target = target;
        Value = value;
    }
}

public sealed class BoundDestructuringAssignmentExpression : BoundNode
{
    public IReadOnlyList<BoundVariableDeclaration> Temporaries { get; }
    public IReadOnlyList<BoundAssignmentExpression> Assignments { get; }
    public BoundNode Result { get; }
    public IReadOnlyList<BoundNode>? ScopedSteps { get; }

    public BoundDestructuringAssignmentExpression(
        IReadOnlyList<BoundVariableDeclaration> temporaries,
        IReadOnlyList<BoundAssignmentExpression> assignments,
        BoundNode result)
        : this(temporaries, assignments, result, null) { }

    private BoundDestructuringAssignmentExpression(
        IReadOnlyList<BoundVariableDeclaration> temporaries,
        IReadOnlyList<BoundAssignmentExpression> assignments,
        BoundNode result,
        IReadOnlyList<BoundNode>? scopedSteps)
        : base(BoundNodeKind.DestructuringAssignmentExpression, result.Type)
    {
        Temporaries = temporaries;
        Assignments = assignments;
        Result = result;
        ScopedSteps = scopedSteps;
    }

    public static BoundDestructuringAssignmentExpression WithScopedSteps(
        IReadOnlyList<BoundVariableDeclaration> temporaries,
        IReadOnlyList<BoundAssignmentExpression> assignments,
        BoundNode result,
        IReadOnlyList<BoundNode> scopedSteps) =>
        new(temporaries, assignments, result, scopedSteps);
}

public sealed class BoundConditionalExpression : BoundNode
{
    public BoundNode Condition { get; }
    public BoundNode WhenTrue { get; }
    public BoundNode WhenFalse { get; }

    public BoundConditionalExpression(BoundNode condition, BoundNode whenTrue, BoundNode whenFalse, TsType type)
        : base(BoundNodeKind.ConditionalExpression, type)
    {
        Condition = condition;
        WhenTrue = whenTrue;
        WhenFalse = whenFalse;
    }
}

public sealed class BoundSequenceExpression : BoundNode
{
    public IReadOnlyList<BoundNode> Expressions { get; }

    public BoundSequenceExpression(IReadOnlyList<BoundNode> expressions)
        : base(BoundNodeKind.SequenceExpression, expressions[^1].Type)
    {
        Expressions = expressions;
    }
}

public sealed class BoundNewExpression : BoundNode
{
    internal OrdinaryErrorConstruction? OrdinaryErrorConstruction { get; set; }
    internal bool IsNativeStringBox { get; init; }
    internal bool IsNativeTextEncoder { get; init; }
    internal bool IsProvenBuiltinDate { get; init; }
    internal bool IsProvenBuiltinUrlSearchParams { get; init; }
    internal ClassSymbol? MathDeclaredAllocation { get; init; }
    internal ClassSymbol? TaggedDeclaredAllocation { get; init; }
    internal ClassSymbol? DeclaredInstanceofAllocation { get; set; }
    internal BoundClassDeclaration? Uint8LengthDeclaration { get; set; }
    public TsType ConstructedType { get; }
    public List<BoundNode> Arguments { get; }

    public BoundNewExpression(TsType type, List<BoundNode> arguments)
        : base(BoundNodeKind.NewExpression, type)
    {
        ConstructedType = type;
        Arguments = arguments;
    }
}

// A receiver binding is not a source parameter. Its private symbol supplies
// an identity for threading a lexical receiver through the existing closure ABI.
public enum BoundReceiverKind
{
    Absent, OrdinaryInvocation, InstanceMethod, ClassPhantom, ForbiddenStaticField
}

public sealed record BoundReceiver(BoundReceiverKind Kind, ParameterSymbol? Symbol = null);

public sealed class BoundThisExpression : BoundNode
{
    public BoundReceiver? Receiver { get; init; }
    public BoundThisExpression(TsType type) : base(BoundNodeKind.ThisExpression, type) { }
}

public sealed class BoundSuperExpression : BoundNode
{
    // RT-97: set on the `super` of a `super.method(...)` call.
    internal SuperCallTarget? Target { get; set; }
    internal TsClassType? Home { get; init; }
    public BoundReceiver? Receiver { get; init; }
    public bool IsLexicalReceiver { get; init; }
    public TsClassType BaseClass { get; }

    public BoundSuperExpression(TsClassType baseClass)
        : base(BoundNodeKind.SuperExpression, baseClass)
    {
        BaseClass = baseClass;
    }
}

public sealed class BoundAwaitExpression : BoundNode
{
    public BoundNode Expression { get; }

    public BoundAwaitExpression(BoundNode expression, TsType elementType)
        : base(BoundNodeKind.AwaitExpression, elementType)
    {
        Expression = expression;
    }
}

public sealed class BoundObjectPropertyNode : BoundNode
{
    public string Key { get; }
    public BoundNode Value { get; }
    public bool IsSpread { get; }
    public BoundNode? ComputedKey { get; }
    public bool IsComputed => ComputedKey != null;

    public BoundObjectPropertyNode(string key, BoundNode value, TsType type, bool isSpread = false, BoundNode? computedKey = null)
        : base(BoundNodeKind.ObjectProperty, type)
    {
        Key = key;
        Value = value;
        IsSpread = isSpread;
        ComputedKey = computedKey;
    }
}

public sealed class BoundObjectLiteralExpression : BoundNode
{
    public List<BoundObjectPropertyNode> Properties { get; }

    public BoundObjectLiteralExpression(List<BoundObjectPropertyNode> properties, TsType type)
        : base(BoundNodeKind.ObjectLiteralExpression, type)
    {
        Properties = properties;
    }
}

public sealed class BoundIndexExpression : BoundNode
{
    // Same optional chain as the node below it (see OptionalChain in the syntax tree).
    internal bool ContinuesChain { get; set; }
    internal bool IsSourceIndexRead { get; set; }
    public bool IsMapStorage { get; init; }
    public BoundNode Object { get; }
    public BoundNode Index { get; }
    public bool IsNullConditional { get; }

    public BoundIndexExpression(BoundNode obj, BoundNode index, TsType type, bool isNullConditional = false)
        : base(BoundNodeKind.IndexExpression, type)
    {
        Object = obj;
        Index = index;
        IsNullConditional = isNullConditional;
    }
}

// Bound statements
public sealed class BoundExpressionStatement : BoundNode
{
    public BoundNode Expression { get; }
    public BoundExpressionStatement(BoundNode expression)
        : base(BoundNodeKind.ExpressionStatement, TsType.Void)
    {
        Expression = expression;
    }
}

public sealed class BoundReturnStatement : BoundNode
{
    public BoundNode? Value { get; }
    internal bool HasExplicitInt64Return { get; init; }
    public BoundReturnStatement(BoundNode? value)
        : base(BoundNodeKind.ReturnStatement, TsType.Void)
    {
        Value = value;
    }
}

public sealed class BoundYieldStatement : BoundNode
{
    public BoundNode? Value { get; }

    public BoundYieldStatement(BoundNode? value)
        : base(BoundNodeKind.YieldStatement, TsType.Void)
    {
        Value = value;
    }
}

public sealed class BoundIfStatement : BoundNode
{
    public BoundNode Condition { get; }
    public BoundNode ThenBranch { get; }
    public BoundNode? ElseBranch { get; }

    public BoundIfStatement(BoundNode condition, BoundNode thenBranch, BoundNode? elseBranch)
        : base(BoundNodeKind.IfStatement, TsType.Void)
    {
        Condition = condition;
        ThenBranch = thenBranch;
        ElseBranch = elseBranch;
    }
}

public sealed class BoundSwitchClause
{
    public BoundNode? Test { get; }
    public List<BoundNode> Statements { get; }
    public bool IsDefault => Test == null;

    public BoundSwitchClause(BoundNode? test, List<BoundNode> statements)
    {
        Test = test;
        Statements = statements;
    }
}

public sealed class BoundSwitchStatement : BoundNode
{
    public BoundNode Expression { get; }
    public List<BoundSwitchClause> Clauses { get; }

    public BoundSwitchStatement(BoundNode expression, List<BoundSwitchClause> clauses)
        : base(BoundNodeKind.SwitchStatement, TsType.Void)
    {
        Expression = expression;
        Clauses = clauses;
    }
}

public sealed class BoundWhileStatement : BoundNode
{
    public BoundNode Condition { get; }
    public BoundNode Body { get; }

    public BoundWhileStatement(BoundNode condition, BoundNode body)
        : base(BoundNodeKind.WhileStatement, TsType.Void)
    {
        Condition = condition;
        Body = body;
    }
}

public sealed class BoundDoWhileStatement : BoundNode
{
    public BoundNode Body { get; }
    public BoundNode Condition { get; }

    public BoundDoWhileStatement(BoundNode body, BoundNode condition)
        : base(BoundNodeKind.DoWhileStatement, TsType.Void)
    {
        Body = body;
        Condition = condition;
    }
}

public sealed class BoundForStatement : BoundNode
{
    public BoundNode? Initializer { get; }
    public BoundNode? Condition { get; }
    public BoundNode? Iterator { get; }
    public BoundNode Body { get; }

    public BoundForStatement(BoundNode? initializer, BoundNode? condition, BoundNode? iterator, BoundNode body)
        : base(BoundNodeKind.ForStatement, TsType.Void)
    {
        Initializer = initializer;
        Condition = condition;
        Iterator = iterator;
        Body = body;
    }
}

public sealed class BoundEnumerateKeysExpression : BoundNode
{
    public BoundNode Operand { get; }

    public BoundEnumerateKeysExpression(BoundNode operand)
        : base(BoundNodeKind.EnumerateKeysExpression, new TsArrayType(TsType.String))
    {
        Operand = operand;
    }
}

public sealed class BoundArraySliceExpression : BoundNode
{
    public BoundNode Source { get; }
    public int Start { get; }
    public BoundArraySliceExpression(BoundNode source, int start)
        : base(BoundNodeKind.ArraySliceExpression, new TsArrayType(TsType.Any))
    {
        Source = source;
        Start = start;
    }
}

public sealed class BoundObjectRestExpression : BoundNode
{
    public BoundNode Source { get; }
    public IReadOnlyList<string> ExcludedKeys { get; }
    public IReadOnlyList<BoundNode>? ScopedExcludedKeys { get; }

    public BoundObjectRestExpression(BoundNode source, IReadOnlyList<string> excludedKeys)
        : this(source, excludedKeys, null) { }

    private BoundObjectRestExpression(BoundNode source, IReadOnlyList<string> excludedKeys, IReadOnlyList<BoundNode>? scopedExcludedKeys)
        : base(BoundNodeKind.ObjectRestExpression, TsType.Any)
    {
        Source = source;
        ExcludedKeys = excludedKeys;
        ScopedExcludedKeys = scopedExcludedKeys;
    }

    public static BoundObjectRestExpression WithScopedExclusions(
        BoundNode source, IReadOnlyList<string> namedKeys, IReadOnlyList<BoundNode> scopedExcludedKeys) =>
        new(source, namedKeys, scopedExcludedKeys);
}

public sealed class BoundNormalizeObjectRestKeyExpression(BoundNode source, BoundNode rawKey)
    : BoundNode(BoundNodeKind.NormalizeObjectRestKeyExpression, TsType.Any)
{
    public BoundNode Source { get; } = source;
    public BoundNode RawKey { get; } = rawKey;
}

public sealed class BoundLoadObjectRestKeyExpression(BoundNode source, BoundNode rawKey, BoundNode normalizedKey)
    : BoundNode(BoundNodeKind.LoadObjectRestKeyExpression, TsType.Any)
{
    public BoundNode Source { get; } = source;
    public BoundNode RawKey { get; } = rawKey;
    public BoundNode NormalizedKey { get; } = normalizedKey;
}

public sealed class BoundBreakStatement : BoundNode
{
    public string? Label { get; }

    public BoundBreakStatement(string? label = null)
        : base(BoundNodeKind.BreakStatement, TsType.Void)
    {
        Label = label;
    }
}

public sealed class BoundContinueStatement : BoundNode
{
    public string? Label { get; }

    public BoundContinueStatement(string? label = null)
        : base(BoundNodeKind.ContinueStatement, TsType.Void)
    {
        Label = label;
    }
}

/// <summary>RT-52: lazy iteration protocol step (0 open, 1 step, 2 value, 3 close) over an iterator cursor.</summary>
public sealed class BoundIterOpExpression : BoundNode
{
    public int Op { get; }
    public BoundNode Operand { get; }

    public BoundIterOpExpression(int op, BoundNode operand, TsType type)
        : base(BoundNodeKind.IterOpExpression, type)
    {
        Op = op;
        Operand = operand;
    }
}

public sealed class BoundIterableValuesExpression : BoundNode
{
    public BoundNode Source { get; }

    public BoundIterableValuesExpression(BoundNode source)
        : base(BoundNodeKind.IterableValuesExpression, new TsArrayType(TsType.Any))
    {
        Source = source;
    }
}

public sealed class BoundLabelledStatement : BoundNode
{
    public string Label { get; }
    public BoundNode Statement { get; }

    public BoundLabelledStatement(string label, BoundNode statement)
        : base(BoundNodeKind.LabelledStatement, TsType.Void)
    {
        Label = label;
        Statement = statement;
    }
}

public sealed class BoundBlockStatement : BoundNode
{
    public List<BoundNode> Statements { get; }
    // RT-52: block that stands for a lazy for...of (iterator decl + try/finally around the real loop); labels
    // and continue/break targets resolve to the inner loop.
    internal bool IsLoopWrapper { get; init; }

    public BoundBlockStatement(List<BoundNode> statements)
        : base(BoundNodeKind.BlockStatement, TsType.Void)
    {
        Statements = statements;
    }
}

public sealed class BoundVariableDeclaration : BoundNode
{
    internal bool IsLet { get; set; }
    public LocalSymbol Symbol { get; }
    public BoundNode? Initializer { get; }

    public BoundVariableDeclaration(LocalSymbol symbol, BoundNode? initializer)
        : base(BoundNodeKind.VariableDeclaration, TsType.Void)
    {
        Symbol = symbol;
        Initializer = initializer;
    }
}

public sealed class BoundThrowStatement : BoundNode
{
    public BoundNode Expression { get; }
    public BoundThrowStatement(BoundNode expression)
        : base(BoundNodeKind.ThrowStatement, TsType.Void)
    {
        Expression = expression;
    }
}

public sealed class BoundTryStatement : BoundNode
{
    public BoundNode TryBlock { get; }
    public Symbol? CatchVariable { get; }
    public BoundNode? CatchBlock { get; }
    public BoundNode? FinallyBlock { get; }

    public BoundTryStatement(BoundNode tryBlock, Symbol? catchVariable, BoundNode? catchBlock, BoundNode? finallyBlock)
        : base(BoundNodeKind.TryStatement, TsType.Void)
    {
        TryBlock = tryBlock;
        CatchVariable = catchVariable;
        CatchBlock = catchBlock;
        FinallyBlock = finallyBlock;
    }
}

// Bound declarations
public sealed class BoundFunctionDeclaration : BoundNode
{
    internal bool IsOrdinaryFactoryDeclaration { get; init; }
    public BoundReceiver? Receiver { get; init; }
    public FunctionSymbol Symbol { get; }
    public BoundNode Body { get; }

    // Variables captured from enclosing functions, in stable order; the
    // closure environment threads their boxes into the callee frame.
    public List<Symbol> CapturedVariables { get; } = new();

    public BoundFunctionDeclaration(FunctionSymbol symbol, BoundNode body)
        : base(BoundNodeKind.FunctionDeclaration, TsType.Void)
    {
        Symbol = symbol;
        Body = body;
    }
}

public sealed class BoundMethodDeclaration : BoundNode
{
    internal bool IsDeclaredMathHook { get; init; }
    internal TypedDotDeclaration? TypedDotDeclaration { get; init; }
    public BoundReceiver? Receiver { get; init; }
    public string ClassName { get; }
    public MethodSymbol Symbol { get; }
    public BoundNode Body { get; }
    public List<BoundNode> Decorators { get; } = new();

    public BoundMethodDeclaration(string className, MethodSymbol symbol, BoundNode body)
        : base(BoundNodeKind.MethodDeclaration, TsType.Void)
    {
        ClassName = className;
        Symbol = symbol;
        Body = body;
    }
}

public sealed class BoundAccessorDeclaration : BoundNode
{
    internal TypedDotDeclaration? TypedDotDeclaration { get; init; }
    public BoundReceiver? Receiver { get; init; }
    public string ClassName { get; }
    public PropertySymbol Symbol { get; }
    public bool IsGetter { get; }
    public ParameterSymbol? Parameter { get; }
    public BoundNode Body { get; }
    public List<BoundNode> Decorators { get; } = new();

    public BoundAccessorDeclaration(string className, PropertySymbol symbol, bool isGetter,
        ParameterSymbol? parameter, BoundNode body)
        : base(BoundNodeKind.AccessorDeclaration, TsType.Void)
    {
        ClassName = className;
        Symbol = symbol;
        IsGetter = isGetter;
        Parameter = parameter;
        Body = body;
    }
}

public sealed class BoundConstructorDeclaration : BoundNode
{
    internal OrdinaryErrorConstruction? OrdinaryErrorConstruction { get; set; }
    public BoundReceiver? Receiver { get; init; }
    public string ClassName { get; }
    public MethodSymbol Symbol { get; }
    public BoundNode Body { get; }

    public BoundConstructorDeclaration(string className, MethodSymbol symbol, BoundNode body)
        : base(BoundNodeKind.ConstructorDeclaration, TsType.Void)
    {
        ClassName = className;
        Symbol = symbol;
        Body = body;
    }
}

public sealed class BoundFieldInitializer : BoundNode
{
    public string ClassName { get; }
    public FieldSymbol Field { get; }
    public List<BoundNode> Decorators { get; } = new();
    public BoundNode? Initializer { get; set; }

    public BoundFieldInitializer(string className, FieldSymbol field)
        : base(BoundNodeKind.FieldInitializer, TsType.Void)
    {
        ClassName = className;
        Field = field;
    }
}

public sealed class BoundStaticBlock : BoundNode
{
    public string ClassName { get; }
    public int Ordinal { get; }
    public BoundNode Body { get; }

    public BoundStaticBlock(string className, int ordinal, BoundNode body)
        : base(BoundNodeKind.StaticBlock, TsType.Void)
    {
        ClassName = className;
        Ordinal = ordinal;
        Body = body;
    }
}

internal readonly record struct Uint8BoundSlot(bool Field, bool Barrier, BoundMethodDeclaration? Method);

public sealed class BoundClassDeclaration : BoundNode
{
    internal OrdinaryErrorConstruction? OrdinaryErrorConstruction { get; set; }
    // RT-12c: link name of the base class for the runtime lineage table ("" when none).
    internal string LineageBase { get; init; } = "";
    // RT-97: "Ancestor::m" for each inherited method a field of the class redeclares.
    internal IReadOnlyList<string> RedeclaredMethods { get; init; } = [];
    internal bool IsUint8LengthOrdinaryClass { get; init; }
    internal bool Uint8LengthHasBaseSyntax { get; init; }
    internal TsClassType? Uint8LengthBaseType { get; init; }
    internal BoundClassDeclaration? Uint8LengthBaseDeclaration { get; set; }
    internal bool HasUint8LengthDescriptor { get; init; }
    internal BoundAccessorDeclaration? Uint8LengthOwnGetter { get; init; }
    internal Uint8BoundSlot Uint8ValueSlot { get; init; }
    internal Uint8BoundSlot Uint8TextSlot { get; init; }
    public ClassSymbol Symbol { get; }
    public List<BoundNode> Members { get; }
    public List<BoundNode> Decorators { get; } = new();

    public BoundClassDeclaration(ClassSymbol symbol, List<BoundNode> members)
        : base(BoundNodeKind.ClassDeclaration, TsType.Void)
    {
        Symbol = symbol;
        Members = members;
    }
}

public sealed class BoundInterfaceDeclaration : BoundNode
{
    public InterfaceSymbol Symbol { get; }
    public BoundInterfaceDeclaration(InterfaceSymbol symbol)
        : base(BoundNodeKind.InterfaceDeclaration, TsType.Void)
    {
        Symbol = symbol;
    }
}

public sealed class BoundEnumDeclaration : BoundNode
{
    public EnumSymbol Symbol { get; }
    public BoundEnumDeclaration(EnumSymbol symbol)
        : base(BoundNodeKind.EnumDeclaration, TsType.Void)
    {
        Symbol = symbol;
    }
}

public sealed class BoundImportDeclaration : BoundNode
{
    public string ModulePath { get; }
    public List<string> ImportedNames { get; }

    public BoundImportDeclaration(string modulePath, List<string> importedNames)
        : base(BoundNodeKind.ImportDeclaration, TsType.Void)
    {
        ModulePath = modulePath;
        ImportedNames = importedNames;
    }
}

public sealed class BoundSourceFile : BoundNode
{
    internal IReadOnlyList<OrdinaryErrorConstruction> OrdinaryErrorConstructions { get; init; } = [];
    internal IReadOnlyList<ClassSymbol> InstanceofDeclarations { get; init; } = [];
    // RT-12c: the module tests classes by name or derives from the builtin Error family, so the
    // whole compilation needs runtime class lineage tables (see IRGenerator.ForceClassLineage).
    internal bool UsesClassLineage { get; init; }
    internal IReadOnlyList<ClassDeclarationRecord> ClassDeclarations { get; init; } = [];
    internal IReadOnlyList<SuperCallTarget> SuperCalls { get; init; } = [];
    internal IReadOnlySet<ClassSymbol> MathHookClasses { get; init; } = new HashSet<ClassSymbol>(ReferenceEqualityComparer.Instance);
    public string FileName { get; }
    public List<BoundNode> Members { get; }

    public BoundSourceFile(string fileName, List<BoundNode> members)
        : base(BoundNodeKind.SourceFile, TsType.Void)
    {
        FileName = fileName;
        Members = members;
    }
}

internal sealed class BoundTemplateObject : BoundNode
{
    // The synthetic input alone is any: existing array/readonly structural
    // assignability has no shape for a dense array with a private raw sibling.
    internal IReadOnlyList<(string Raw, string? Cooked)> Segments { get; }
    internal BoundTemplateObject(System.Collections.Immutable.ImmutableArray<TemplateSegment> segments)
        : base(BoundNodeKind.LiteralExpression, TsType.Any) =>
        Segments = segments.Select(segment => (segment.Raw, segment.Cooked)).ToArray();
}
