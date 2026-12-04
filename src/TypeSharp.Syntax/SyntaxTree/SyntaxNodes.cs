[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("TypeSharp.Semantics")]

namespace TypeSharp.Syntax.SyntaxTree;

public enum SyntaxNodeType
{
    // Expressions
    LiteralExpression,
    IdentifierExpression,
    BinaryExpression,
    UnaryExpression,
    CallExpression,
    MemberAccessExpression,
    IndexExpression,
    ConditionalExpression,
    AssignmentExpression,
    NewExpression,
    ThisExpression,
    SuperExpression,
    LambdaExpression,
    ClassExpression,
    AwaitExpression,
    TypeofExpression,
    VoidExpression,
    DeleteExpression,
    SpreadExpression,
    RegexLiteralExpression,
    ObjectLiteralExpression,
    ArrayLiteralExpression,
    AsExpression,
    SatisfiesExpression,
    ForOfStatement,
    ForInStatement,
    LabelledStatement,
    VariableDeclarationList,
    DestructuringVariableDeclaration,
    TypeofExpressionNode,

    // Statements
    ExpressionStatement,
    ReturnStatement,
    YieldStatement,
    IfStatement,
    SwitchStatement,
    SwitchClause,
    WhileStatement,
    DoWhileStatement,
    ForStatement,
    BreakStatement,
    ContinueStatement,
    BlockStatement,
    VariableDeclaration,
    ThrowStatement,
    TryStatement,
    MatchStatement,

    // Declarations
    FunctionDeclaration,
    ClassDeclaration,
    InterfaceDeclaration,
    EnumDeclaration,
    TypeAliasDeclaration,
    ImportDeclaration,
    ExportDeclaration,
    ModuleDeclaration,

    // Parameters & Members
    Parameter,
    TypeAnnotation,
    GenericParameter,
    GenericConstraint,
    PropertyDeclaration,
    MethodDeclaration,
    AccessorDeclaration,
    ConstructorDeclaration,
    FieldDeclaration,
    StaticBlock,
    IndexSignature,
    EnumMember,
    Modifier,

    // Types
    PrimitiveType,
    LiteralType,
    NamedType,
    ArrayType,
    IndexedAccessType,
    MapType,
    PromiseType,
    NullableType,
    UnionType,
    IntersectionType,
    TupleType,
    FunctionType,

    // Module
    SourceFile,
    NamedImport,
    WildcardImport,

    // Misc
    Decorator,
    CommentTrivia,

    // Appended at the end so the numeric values of the existing members do not move.
    OmittedExpression,
    // RT-51: comma operator.
    SequenceExpression,
}

public abstract class SyntaxNode
{
    public SyntaxNodeType NodeType { get; }
    public SourceRange Range { get; set; }

    protected SyntaxNode(SyntaxNodeType nodeType, SourceRange range)
    {
        NodeType = nodeType;
        Range = range;
    }

    public abstract IEnumerable<SyntaxNode> GetChildren();
}

public abstract class ExpressionSyntax : SyntaxNode
{
    protected ExpressionSyntax(SyntaxNodeType nodeType, SourceRange range) : base(nodeType, range) { }
}

public abstract class StatementSyntax : SyntaxNode
{
    protected StatementSyntax(SyntaxNodeType nodeType, SourceRange range) : base(nodeType, range) { }
}

public abstract class DeclarationSyntax : SyntaxNode
{
    public List<SyntaxToken> Modifiers { get; set; } = new();
    protected DeclarationSyntax(SyntaxNodeType nodeType, SourceRange range) : base(nodeType, range) { }
}

public abstract class TypeSyntax : SyntaxNode
{
    protected TypeSyntax(SyntaxNodeType nodeType, SourceRange range) : base(nodeType, range) { }
}

public sealed class SyntaxToken
{
    public Token Token { get; }
    public SyntaxToken(Token token) => Token = token;
}

// Source file root
internal readonly record struct ParsedTopLevelExport(SourceLocation Keyword, SyntaxNode? Declaration);

public sealed class SourceFileSyntax : SyntaxNode
{
    internal IReadOnlyList<ParsedTopLevelExport> ParsedTopLevelExports { get; init; } = [];
    public string FileName { get; }
    public List<SyntaxNode> Members { get; }

    public SourceFileSyntax(string fileName, List<SyntaxNode> members, SourceRange range)
        : base(SyntaxNodeType.SourceFile, range)
    {
        FileName = fileName;
        Members = members;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Members;
}

// Expressions
public sealed class LiteralExpressionSyntax : ExpressionSyntax
{
    public Token Token { get; }

    public LiteralExpressionSyntax(Token token, SourceRange range)
        : base(SyntaxNodeType.LiteralExpression, range)
    {
        Token = token;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class IdentifierExpressionSyntax : ExpressionSyntax
{
    public string Name { get; }

    public IdentifierExpressionSyntax(string name, SourceRange range)
        : base(SyntaxNodeType.IdentifierExpression, range)
    {
        Name = name;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class BinaryExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Left { get; }
    public Token OperatorToken { get; }
    public ExpressionSyntax Right { get; }

    internal bool IsOrdinarySourcePlus { get; init; }

    public BinaryExpressionSyntax(ExpressionSyntax left, Token op, ExpressionSyntax right, SourceRange range)
        : base(SyntaxNodeType.BinaryExpression, range)
    {
        Left = left;
        OperatorToken = op;
        Right = right;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Left, Right };
}

public sealed class UnaryExpressionSyntax : ExpressionSyntax
{
    public Token OperatorToken { get; }
    public ExpressionSyntax Operand { get; }
    public bool IsPrefix { get; }

    public UnaryExpressionSyntax(Token op, ExpressionSyntax operand, bool isPrefix, SourceRange range)
        : base(SyntaxNodeType.UnaryExpression, range)
    {
        OperatorToken = op;
        Operand = operand;
        IsPrefix = isPrefix;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Operand };
}

public class CallExpressionSyntax : ExpressionSyntax
{
    // Optional chain flags: see MemberAccessExpressionSyntax.
    public bool ContinuesChain { get; internal set; }
    public bool IsChainRoot { get; internal set; }
    internal bool HasPlainSuperCall { get; init; }
    internal bool HasExplicitCallTypeArgumentList { get; init; }
    internal bool WasParenthesized { get; set; }
    public ExpressionSyntax Callee { get; }
    public List<TypeSyntax> TypeArguments { get; }
    public List<ExpressionSyntax> Arguments { get; }
    public bool IsNullConditional { get; }

    public CallExpressionSyntax(
        ExpressionSyntax callee,
        List<TypeSyntax> typeArguments,
        List<ExpressionSyntax> arguments,
        SourceRange range,
        bool isNullConditional = false)
        : base(SyntaxNodeType.CallExpression, range)
    {
        Callee = callee;
        TypeArguments = typeArguments;
        Arguments = arguments;
        IsNullConditional = isNullConditional;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return Callee;
        foreach (var typeArg in TypeArguments) yield return typeArg;
        foreach (var arg in Arguments) yield return arg;
    }
}

public sealed class SpreadExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Expression { get; }

    public SpreadExpressionSyntax(ExpressionSyntax expression, SourceRange range)
        : base(SyntaxNodeType.SpreadExpression, range)
    {
        Expression = expression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Expression };
}

public sealed class RegexLiteralExpressionSyntax : ExpressionSyntax
{
    public string Pattern { get; }
    public string Flags { get; }

    public RegexLiteralExpressionSyntax(string pattern, string flags, SourceRange range)
        : base(SyntaxNodeType.RegexLiteralExpression, range)
    {
        Pattern = pattern;
        Flags = flags;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class MemberAccessExpressionSyntax : ExpressionSyntax
{
    // ContinuesChain: this link belongs to the same optional chain as its Object (it follows a `?.` link
    // in the same postfix sequence; a parenthesis starts a new chain). IsChainRoot: last link of a chain
    // that contains a `?.`; the whole chain short-circuits to undefined at this node.
    public bool ContinuesChain { get; internal set; }
    public bool IsChainRoot { get; internal set; }
    public ExpressionSyntax Object { get; }
    public string MemberName { get; }
    public bool IsNullConditional { get; }

    public MemberAccessExpressionSyntax(ExpressionSyntax obj, string memberName, bool isNullConditional, SourceRange range)
        : base(SyntaxNodeType.MemberAccessExpression, range)
    {
        Object = obj;
        MemberName = memberName;
        IsNullConditional = isNullConditional;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Object };
}

public sealed class IndexExpressionSyntax : ExpressionSyntax
{
    public bool ContinuesChain { get; internal set; }
    public bool IsChainRoot { get; internal set; }
    public ExpressionSyntax Object { get; }
    public ExpressionSyntax Index { get; }
    public bool IsNullConditional { get; }

    public IndexExpressionSyntax(ExpressionSyntax obj, ExpressionSyntax index, SourceRange range, bool isNullConditional = false)
        : base(SyntaxNodeType.IndexExpression, range)
    {
        Object = obj;
        Index = index;
        IsNullConditional = isNullConditional;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Object, Index };
}

public sealed class ConditionalExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Condition { get; }
    public ExpressionSyntax WhenTrue { get; }
    public ExpressionSyntax WhenFalse { get; }

    public ConditionalExpressionSyntax(ExpressionSyntax condition, ExpressionSyntax whenTrue, ExpressionSyntax whenFalse, SourceRange range)
        : base(SyntaxNodeType.ConditionalExpression, range)
    {
        Condition = condition;
        WhenTrue = whenTrue;
        WhenFalse = whenFalse;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Condition, WhenTrue, WhenFalse };
}

/// <summary>RT-51: comma operator `a, b, c` (for headers, statement position, parentheses).</summary>
public sealed class SequenceExpressionSyntax : ExpressionSyntax
{
    public IReadOnlyList<ExpressionSyntax> Expressions { get; }

    public SequenceExpressionSyntax(IReadOnlyList<ExpressionSyntax> expressions, SourceRange range)
        : base(SyntaxNodeType.SequenceExpression, range)
    {
        Expressions = expressions;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Expressions;
}

public sealed class AssignmentExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Target { get; }
    public Token OperatorToken { get; }
    public ExpressionSyntax Value { get; }

    public AssignmentExpressionSyntax(ExpressionSyntax target, Token op, ExpressionSyntax value, SourceRange range)
        : base(SyntaxNodeType.AssignmentExpression, range)
    {
        Target = target;
        OperatorToken = op;
        Value = value;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Target, Value };
}

public sealed class NewExpressionSyntax : ExpressionSyntax
{
    internal bool HasPlainNamedAllocation { get; init; }
    public TypeSyntax Type { get; }
    public List<ExpressionSyntax> Arguments { get; }

    public NewExpressionSyntax(TypeSyntax type, List<ExpressionSyntax> arguments, SourceRange range)
        : base(SyntaxNodeType.NewExpression, range)
    {
        Type = type;
        Arguments = arguments;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return Type;
        foreach (var arg in Arguments) yield return arg;
    }
}

public sealed class ThisExpressionSyntax : ExpressionSyntax
{
    public ThisExpressionSyntax(SourceRange range) : base(SyntaxNodeType.ThisExpression, range) { }
    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

// An elided array element (`[, b]`): only meaningful inside a destructuring pattern.
public sealed class OmittedExpressionSyntax : ExpressionSyntax
{
    public OmittedExpressionSyntax(SourceRange range) : base(SyntaxNodeType.OmittedExpression, range) { }
    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class SuperExpressionSyntax : ExpressionSyntax
{
    internal bool WasParenthesized { get; set; }
    public SuperExpressionSyntax(SourceRange range) : base(SyntaxNodeType.SuperExpression, range) { }
    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class LambdaExpressionSyntax : ExpressionSyntax
{
    public List<ParameterSyntax> Parameters { get; }
    public TypeSyntax? ReturnType { get; }
    public SyntaxNode Body { get; }
    public bool IsAsync { get; }
    public bool IsOrdinaryFunction { get; init; }
    /// <summary>Object-literal shorthand method `name(...) {}` desugared to a function expression.</summary>
    public bool IsMethodShorthand { get; init; }
    internal string? OrdinarySelfName { get; init; }
    public bool IsGenerator { get; }
    public List<GenericParameterSyntax> GenericParameters { get; } = new();

    public LambdaExpressionSyntax(List<ParameterSyntax> parameters, TypeSyntax? returnType, SyntaxNode body, bool isAsync, SourceRange range, bool isGenerator = false)
        : base(SyntaxNodeType.LambdaExpression, range)
    {
        Parameters = parameters;
        ReturnType = returnType;
        Body = body;
        IsAsync = isAsync;
        IsGenerator = isGenerator;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var p in Parameters) yield return p;
        if (ReturnType != null) yield return ReturnType;
        yield return Body;
    }
}

public sealed class ClassExpressionSyntax : ExpressionSyntax
{
    public string? Name { get; }
    public List<GenericParameterSyntax> GenericParameters { get; } = new();
    public TypeSyntax? BaseType { get; set; }
    public List<TypeSyntax> ImplementedInterfaces { get; } = new();
    public List<SyntaxNode> Members { get; }
    public bool IsAbstract { get; set; }
    public List<DecoratorSyntax> Decorators { get; } = new();

    public ClassExpressionSyntax(string? name, List<SyntaxNode> members, SourceRange range)
        : base(SyntaxNodeType.ClassExpression, range)
    {
        Name = name;
        Members = members;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var d in Decorators) yield return d;
        foreach (var g in GenericParameters) yield return g;
        if (BaseType != null) yield return BaseType;
        foreach (var iface in ImplementedInterfaces) yield return iface;
        foreach (var m in Members) yield return m;
    }
}

public sealed class AsExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Expression { get; }
    public TypeSyntax TargetType { get; }

    public AsExpressionSyntax(ExpressionSyntax expression, TypeSyntax targetType, SourceRange range)
        : base(SyntaxNodeType.AsExpression, range)
    {
        Expression = expression;
        TargetType = targetType;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Expression, TargetType };
}

public sealed class SatisfiesExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Expression { get; }
    public TypeSyntax TargetType { get; }

    public SatisfiesExpressionSyntax(ExpressionSyntax expression, TypeSyntax targetType, SourceRange range)
        : base(SyntaxNodeType.SatisfiesExpression, range)
    {
        Expression = expression;
        TargetType = targetType;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Expression, TargetType };
}

public sealed class AwaitExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Expression { get; }

    public AwaitExpressionSyntax(ExpressionSyntax expression, SourceRange range)
        : base(SyntaxNodeType.AwaitExpression, range)
    {
        Expression = expression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Expression };
}

public class ObjectPropertySyntax : SyntaxNode
{
    public string Key { get; }
    public ExpressionSyntax Value { get; }

    // Parser provenance; the public node shape alone cannot distinguish textual and numeric names.
    internal bool IsTextualDataProperty { get; init; }

    public ObjectPropertySyntax(string key, ExpressionSyntax value, SourceRange range)
        : base(SyntaxNodeType.PropertyDeclaration, range)
    {
        Key = key;
        Value = value;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Value };
}

public sealed class ObjectSpreadPropertySyntax : ObjectPropertySyntax
{
    public ObjectSpreadPropertySyntax(ExpressionSyntax value, SourceRange range)
        : base(string.Empty, value, range)
    {
    }
}

public sealed class ArrayLiteralExpressionSyntax : ExpressionSyntax
{
    public List<ExpressionSyntax> Elements { get; }

    public ArrayLiteralExpressionSyntax(List<ExpressionSyntax> elements, SourceRange range)
        : base(SyntaxNodeType.ArrayLiteralExpression, range)
    {
        Elements = elements;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Elements.Cast<SyntaxNode>();
}

public sealed class ObjectLiteralExpressionSyntax : ExpressionSyntax
{
    public List<ObjectPropertySyntax> Properties { get; }

    public ObjectLiteralExpressionSyntax(List<ObjectPropertySyntax> properties, SourceRange range)
        : base(SyntaxNodeType.ObjectLiteralExpression, range)
    {
        Properties = properties;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Properties.Cast<SyntaxNode>();
}

// Statements
public sealed class ExpressionStatementSyntax : StatementSyntax
{
    public ExpressionSyntax Expression { get; }

    public ExpressionStatementSyntax(ExpressionSyntax expression, SourceRange range)
        : base(SyntaxNodeType.ExpressionStatement, range)
    {
        Expression = expression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Expression };
}

public sealed class ReturnStatementSyntax : StatementSyntax
{
    public ExpressionSyntax? Value { get; }

    public ReturnStatementSyntax(ExpressionSyntax? value, SourceRange range)
        : base(SyntaxNodeType.ReturnStatement, range)
    {
        Value = value;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (Value != null) yield return Value;
    }
}

public sealed class IfStatementSyntax : StatementSyntax
{
    public ExpressionSyntax Condition { get; }
    public StatementSyntax ThenBranch { get; }
    public StatementSyntax? ElseBranch { get; }

    public IfStatementSyntax(ExpressionSyntax condition, StatementSyntax thenBranch, StatementSyntax? elseBranch, SourceRange range)
        : base(SyntaxNodeType.IfStatement, range)
    {
        Condition = condition;
        ThenBranch = thenBranch;
        ElseBranch = elseBranch;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return Condition;
        yield return ThenBranch;
        if (ElseBranch != null) yield return ElseBranch;
    }
}

public sealed class YieldStatementSyntax : StatementSyntax
{
    public ExpressionSyntax? Value { get; }

    public YieldStatementSyntax(ExpressionSyntax? value, SourceRange range)
        : base(SyntaxNodeType.YieldStatement, range)
    {
        Value = value;
    }

    public override IEnumerable<SyntaxNode> GetChildren() =>
        Value != null ? new[] { Value } : Enumerable.Empty<SyntaxNode>();
}

// A computed key is kept as an expression so it is evaluated exactly once at
// object construction time.  Collapsing it to a string in the parser would
// lose both side effects and the JavaScript property-key conversion rules.
public sealed class ComputedObjectPropertySyntax : ObjectPropertySyntax
{
    public ExpressionSyntax KeyExpression { get; }

    public ComputedObjectPropertySyntax(ExpressionSyntax keyExpression, ExpressionSyntax value, SourceRange range)
        : base(string.Empty, value, range)
    {
        KeyExpression = keyExpression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { KeyExpression, Value };
}

public sealed class SwitchClauseSyntax : SyntaxNode
{
    public ExpressionSyntax? Test { get; }
    public List<SyntaxNode> Statements { get; }
    public bool IsDefault => Test == null;

    public SwitchClauseSyntax(ExpressionSyntax? test, List<SyntaxNode> statements, SourceRange range)
        : base(SyntaxNodeType.SwitchClause, range)
    {
        Test = test;
        Statements = statements;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (Test != null) yield return Test;
        foreach (var statement in Statements) yield return statement;
    }
}

public sealed class SwitchStatementSyntax : StatementSyntax
{
    public ExpressionSyntax Expression { get; }
    public List<SwitchClauseSyntax> Clauses { get; }

    public SwitchStatementSyntax(ExpressionSyntax expression, List<SwitchClauseSyntax> clauses, SourceRange range)
        : base(SyntaxNodeType.SwitchStatement, range)
    {
        Expression = expression;
        Clauses = clauses;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return Expression;
        foreach (var clause in Clauses) yield return clause;
    }
}

public sealed class WhileStatementSyntax : StatementSyntax
{
    public ExpressionSyntax Condition { get; }
    public StatementSyntax Body { get; }

    public WhileStatementSyntax(ExpressionSyntax condition, StatementSyntax body, SourceRange range)
        : base(SyntaxNodeType.WhileStatement, range)
    {
        Condition = condition;
        Body = body;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Condition, Body };
}

public sealed class DoWhileStatementSyntax : StatementSyntax
{
    public StatementSyntax Body { get; }
    public ExpressionSyntax Condition { get; }

    public DoWhileStatementSyntax(StatementSyntax body, ExpressionSyntax condition, SourceRange range)
        : base(SyntaxNodeType.DoWhileStatement, range)
    {
        Body = body;
        Condition = condition;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Body, Condition };
}

public sealed class ForStatementSyntax : StatementSyntax
{
    public SyntaxNode? Initializer { get; }
    public ExpressionSyntax? Condition { get; }
    public ExpressionSyntax? Iterator { get; }
    public StatementSyntax Body { get; }

    public ForStatementSyntax(SyntaxNode? initializer, ExpressionSyntax? condition, ExpressionSyntax? iterator, StatementSyntax body, SourceRange range)
        : base(SyntaxNodeType.ForStatement, range)
    {
        Initializer = initializer;
        Condition = condition;
        Iterator = iterator;
        Body = body;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (Initializer != null) yield return Initializer;
        if (Condition != null) yield return Condition;
        if (Iterator != null) yield return Iterator;
        yield return Body;
    }
}

public sealed class BreakStatementSyntax : StatementSyntax
{
    public string? Label { get; }

    public BreakStatementSyntax(SourceRange range, string? label = null)
        : base(SyntaxNodeType.BreakStatement, range)
    {
        Label = label;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield break;
    }
}

public sealed class ContinueStatementSyntax : StatementSyntax
{
    public string? Label { get; }

    public ContinueStatementSyntax(SourceRange range, string? label = null)
        : base(SyntaxNodeType.ContinueStatement, range)
    {
        Label = label;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield break;
    }
}

public sealed class BlockStatementSyntax : StatementSyntax
{
    public List<SyntaxNode> Statements { get; }

    public BlockStatementSyntax(List<SyntaxNode> statements, SourceRange range)
        : base(SyntaxNodeType.BlockStatement, range)
    {
        Statements = statements;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Statements;
}

public sealed class VariableDeclarationSyntax : StatementSyntax
{
    internal bool IsLet { get; init; }
    // RT-51: `var` declarator (function-scoped, hoisted by the binder).
    public bool IsVar { get; init; }
    public string Name { get; }
    public TypeSyntax? TypeAnnotation { get; }
    public ExpressionSyntax? Initializer { get; }
    public bool IsConst { get; }
    public bool IsExported { get; set; }
    public string? ExportName { get; set; }

    public VariableDeclarationSyntax(string name, TypeSyntax? typeAnnotation, ExpressionSyntax? initializer, bool isConst, SourceRange range)
        : base(SyntaxNodeType.VariableDeclaration, range)
    {
        Name = name;
        TypeAnnotation = typeAnnotation;
        Initializer = initializer;
        IsConst = isConst;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (TypeAnnotation != null) yield return TypeAnnotation;
        if (Initializer != null) yield return Initializer;
    }
}

public sealed class ThrowStatementSyntax : StatementSyntax
{
    public ExpressionSyntax Expression { get; }

    public ThrowStatementSyntax(ExpressionSyntax expression, SourceRange range)
        : base(SyntaxNodeType.ThrowStatement, range)
    {
        Expression = expression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Expression };
}

public sealed class TryStatementSyntax : StatementSyntax
{
    public BlockStatementSyntax TryBlock { get; }
    public string? CatchVariable { get; }
    public TypeSyntax? CatchType { get; }
    public BlockStatementSyntax? CatchBlock { get; }
    public BlockStatementSyntax? FinallyBlock { get; }

    public TryStatementSyntax(BlockStatementSyntax tryBlock, string? catchVariable, TypeSyntax? catchType, BlockStatementSyntax? catchBlock, BlockStatementSyntax? finallyBlock, SourceRange range)
        : base(SyntaxNodeType.TryStatement, range)
    {
        TryBlock = tryBlock;
        CatchVariable = catchVariable;
        CatchType = catchType;
        CatchBlock = catchBlock;
        FinallyBlock = finallyBlock;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return TryBlock;
        if (CatchBlock != null) yield return CatchBlock;
        if (FinallyBlock != null) yield return FinallyBlock;
    }
}

// Declarations
public sealed class FunctionDeclarationSyntax : DeclarationSyntax
{
    internal bool HasPlainPrimitiveExportHeader { get; init; }
    public string Name { get; }
    public List<ParameterSyntax> Parameters { get; }
    public TypeSyntax? ReturnType { get; }
    public SyntaxNode Body { get; }
    public bool IsAsync { get; }
    public bool IsGenerator { get; }
    public bool IsOverloadSignature { get; }
    public List<GenericParameterSyntax> GenericParameters { get; } = new();

    public FunctionDeclarationSyntax(string name, List<ParameterSyntax> parameters, TypeSyntax? returnType, SyntaxNode body, bool isAsync, SourceRange range, bool isGenerator = false, bool isOverloadSignature = false)
        : base(SyntaxNodeType.FunctionDeclaration, range)
    {
        Name = name;
        Parameters = parameters;
        ReturnType = returnType;
        Body = body;
        IsAsync = isAsync;
        IsGenerator = isGenerator;
        IsOverloadSignature = isOverloadSignature;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var p in Parameters) yield return p;
        if (ReturnType != null) yield return ReturnType;
        yield return Body;
    }
}

public sealed class ClassDeclarationSyntax : DeclarationSyntax
{
    internal bool HasPlainErrorHeader { get; init; }
    public string Name { get; }
    public List<GenericParameterSyntax> GenericParameters { get; set; } = new();
    public TypeSyntax? BaseType { get; set; }
    public List<TypeSyntax> ImplementedInterfaces { get; } = new();
    public List<SyntaxNode> Members { get; }
    public bool IsAbstract { get; set; }
    public List<DecoratorSyntax> Decorators { get; } = new();

    public ClassDeclarationSyntax(string name, List<SyntaxNode> members, SourceRange range)
        : base(SyntaxNodeType.ClassDeclaration, range)
    {
        Name = name;
        Members = members;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var d in Decorators) yield return d;
        foreach (var g in GenericParameters) yield return g;
        if (BaseType != null) yield return BaseType;
        foreach (var iface in ImplementedInterfaces) yield return iface;
        foreach (var m in Members) yield return m;
    }
}

public sealed class InterfaceDeclarationSyntax : DeclarationSyntax
{
    public string Name { get; }
    public List<GenericParameterSyntax> GenericParameters { get; set; } = new();
    public List<TypeSyntax> ExtendedInterfaces { get; } = new();
    public List<SyntaxNode> Members { get; }

    public InterfaceDeclarationSyntax(string name, List<SyntaxNode> members, SourceRange range)
        : base(SyntaxNodeType.InterfaceDeclaration, range)
    {
        Name = name;
        Members = members;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Members;
}

public sealed class EnumDeclarationSyntax : DeclarationSyntax
{
    public string Name { get; }
    public List<EnumMemberSyntax> Members { get; }
    public bool HasNonOrdinarySourcePrefix { get; internal init; }

    public EnumDeclarationSyntax(string name, List<EnumMemberSyntax> members, SourceRange range)
        : base(SyntaxNodeType.EnumDeclaration, range)
    {
        Name = name;
        Members = members;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Members.Cast<SyntaxNode>();
}

public sealed class TypeAliasDeclarationSyntax : DeclarationSyntax
{
    public string Name { get; }
    public TypeSyntax Type { get; }
    public List<GenericParameterSyntax> GenericParameters { get; } = new();

    public TypeAliasDeclarationSyntax(string name, TypeSyntax type, SourceRange range)
        : base(SyntaxNodeType.TypeAliasDeclaration, range)
    {
        Name = name;
        Type = type;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Type };
}

public sealed class ImportDeclarationSyntax : DeclarationSyntax
{
    public List<NamedImportSyntax> NamedImports { get; set; } = new();
    public bool IsWildcard { get; set; }
    public bool IsTypeOnly { get; set; }
    public string? DefaultImport { get; set; }
    public Dictionary<string, string> Attributes { get; } = new(StringComparer.Ordinal);
    public string ModulePath { get; }

    public ImportDeclarationSyntax(string modulePath, SourceRange range)
        : base(SyntaxNodeType.ImportDeclaration, range)
    {
        ModulePath = modulePath;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => NamedImports;
}

public enum ExportDeclarationKind
{
    Named,
    Star,
}

public sealed class ExportDeclarationSyntax : DeclarationSyntax
{
    public ExportDeclarationKind ExportKind { get; }
    public List<NamedImportSyntax> Specifiers { get; } = new();
    public string? ModulePath { get; }
    public bool IsTypeOnly { get; }

    public ExportDeclarationSyntax(
        ExportDeclarationKind exportKind,
        IEnumerable<NamedImportSyntax> specifiers,
        string? modulePath,
        bool isTypeOnly,
        SourceRange range)
        : base(SyntaxNodeType.ExportDeclaration, range)
    {
        ExportKind = exportKind;
        Specifiers.AddRange(specifiers);
        ModulePath = modulePath;
        IsTypeOnly = isTypeOnly;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Specifiers;
}

// Members
public sealed class PropertyDeclarationSyntax : SyntaxNode
{
    public string Name { get; }
    public TypeSyntax TypeAnnotation { get; }
    public ExpressionSyntax? Initializer { get; }
    public bool IsReadonly { get; }

    public PropertyDeclarationSyntax(string name, TypeSyntax typeAnnotation, ExpressionSyntax? initializer, bool isReadonly, SourceRange range)
        : base(SyntaxNodeType.PropertyDeclaration, range)
    {
        Name = name;
        TypeAnnotation = typeAnnotation;
        Initializer = initializer;
        IsReadonly = isReadonly;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return TypeAnnotation;
        if (Initializer != null) yield return Initializer;
    }
}

public sealed class MethodDeclarationSyntax : SyntaxNode
{
    /// <summary>Interface member declared `name?(...)`; modelled as an optional function-typed property.</summary>
    public bool IsOptional { get; set; }
    internal bool HasNonPublicAccess { get; init; }
    public string Name { get; }
    public List<ParameterSyntax> Parameters { get; }
    public TypeSyntax? ReturnType { get; }
    public SyntaxNode? Body { get; }
    public bool IsAsync { get; }
    public bool IsStatic { get; }
    public bool IsAbstract { get; }
    public bool IsPrivateName { get; }
    public List<GenericParameterSyntax> GenericParameters { get; } = new();
    public List<DecoratorSyntax> Decorators { get; } = new();

    public MethodDeclarationSyntax(string name, List<ParameterSyntax> parameters, TypeSyntax? returnType, SyntaxNode? body, bool isAsync, SourceRange range,
        bool isStatic = false, bool isAbstract = false, bool isPrivateName = false)
        : base(SyntaxNodeType.MethodDeclaration, range)
    {
        Name = name;
        Parameters = parameters;
        ReturnType = returnType;
        Body = body;
        IsAsync = isAsync;
        IsStatic = isStatic;
        IsAbstract = isAbstract;
        IsPrivateName = isPrivateName;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var g in GenericParameters) yield return g;
        foreach (var p in Parameters) yield return p;
        if (ReturnType != null) yield return ReturnType;
        if (Body != null) yield return Body;
    }
}

public sealed class AccessorDeclarationSyntax : SyntaxNode
{
    internal bool HasNonPublicAccess { get; init; }
    public string Name { get; }
    public bool IsGetter { get; }
    public ParameterSyntax? Parameter { get; }
    public TypeSyntax? TypeAnnotation { get; }
    public SyntaxNode? Body { get; }
    public bool IsStatic { get; }
    public bool IsAbstract { get; }
    public bool IsPrivateName { get; }
    public List<DecoratorSyntax> Decorators { get; } = new();

    public AccessorDeclarationSyntax(string name, bool isGetter, ParameterSyntax? parameter,
        TypeSyntax? typeAnnotation, SyntaxNode? body, SourceRange range,
        bool isStatic = false, bool isAbstract = false, bool isPrivateName = false)
        : base(SyntaxNodeType.AccessorDeclaration, range)
    {
        Name = name;
        IsGetter = isGetter;
        Parameter = parameter;
        TypeAnnotation = typeAnnotation;
        Body = body;
        IsStatic = isStatic;
        IsAbstract = isAbstract;
        IsPrivateName = isPrivateName;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var d in Decorators) yield return d;
        if (Parameter != null) yield return Parameter;
        if (TypeAnnotation != null) yield return TypeAnnotation;
        if (Body != null) yield return Body;
    }
}

public sealed class ConstructorDeclarationSyntax : SyntaxNode
{
    internal bool HasPlainConstructorHeader { get; init; }
    public List<ParameterSyntax> Parameters { get; }
    public SyntaxNode Body { get; }
    public List<DecoratorSyntax> Decorators { get; } = new();

    public ConstructorDeclarationSyntax(List<ParameterSyntax> parameters, SyntaxNode body, SourceRange range)
        : base(SyntaxNodeType.ConstructorDeclaration, range)
    {
        Parameters = parameters;
        Body = body;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var p in Parameters) yield return p;
        yield return Body;
    }
}

public sealed class FieldDeclarationSyntax : SyntaxNode
{
    internal bool HasPlainFieldHeader { get; init; }
    internal bool HasTypeAnnotation { get; init; }
    internal bool HasNonPublicAccess { get; init; }
    public string Name { get; }
    public TypeSyntax TypeAnnotation { get; }
    public ExpressionSyntax? Initializer { get; }
    public bool IsReadonly { get; }
    public bool IsStatic { get; }
    public bool IsAbstract { get; }
    public bool IsPrivateName { get; }
    public List<DecoratorSyntax> Decorators { get; } = new();

    public FieldDeclarationSyntax(string name, TypeSyntax typeAnnotation, ExpressionSyntax? initializer, SourceRange range,
        bool isReadonly = false, bool isStatic = false, bool isAbstract = false, bool isPrivateName = false)
        : base(SyntaxNodeType.FieldDeclaration, range)
    {
        Name = name;
        TypeAnnotation = typeAnnotation;
        Initializer = initializer;
        IsReadonly = isReadonly;
        IsStatic = isStatic;
        IsAbstract = isAbstract;
        IsPrivateName = isPrivateName;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return TypeAnnotation;
        if (Initializer != null) yield return Initializer;
    }
}

public sealed class StaticBlockSyntax : SyntaxNode
{
    public BlockStatementSyntax Body { get; }

    public StaticBlockSyntax(BlockStatementSyntax body, SourceRange range)
        : base(SyntaxNodeType.StaticBlock, range)
    {
        Body = body;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Body };
}

public sealed class IndexSignatureSyntax : SyntaxNode
{
    public string ParameterName { get; }
    public TypeSyntax KeyType { get; }
    public TypeSyntax ValueType { get; }
    public bool IsReadonly { get; }

    public IndexSignatureSyntax(string parameterName, TypeSyntax keyType, TypeSyntax valueType, bool isReadonly, SourceRange range)
        : base(SyntaxNodeType.IndexSignature, range)
    {
        ParameterName = parameterName;
        KeyType = keyType;
        ValueType = valueType;
        IsReadonly = isReadonly;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { KeyType, ValueType };
}

public sealed class DecoratorSyntax : SyntaxNode
{
    public ExpressionSyntax Expression { get; }

    public DecoratorSyntax(ExpressionSyntax expression, SourceRange range)
        : base(SyntaxNodeType.Decorator, range)
    {
        Expression = expression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Expression };
}

public sealed class EnumMemberSyntax : SyntaxNode
{
    public string Name { get; }
    public ExpressionSyntax? Value { get; }

    public EnumMemberSyntax(string name, ExpressionSyntax? value, SourceRange range)
        : base(SyntaxNodeType.EnumMember, range)
    {
        Name = name;
        Value = value;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (Value != null) yield return Value;
    }
}

// Parameters & Types
public sealed class ParameterSyntax : SyntaxNode
{
    internal bool HasPlainPrimitiveParameter { get; init; }
    internal bool HasNonPublicAccess { get; init; }
    public string Name { get; }
    public TypeSyntax TypeAnnotation { get; }
    public bool TypeWasInferred { get; }
    public ExpressionSyntax? DefaultValue { get; }
    public bool IsRest { get; }

    // TypeScript constructor parameter properties: `constructor(private x: T)`
    // declares a field and assigns it from the parameter.
    public bool IsPropertyParameter { get; set; }

    public ParameterSyntax(
        string name,
        TypeSyntax typeAnnotation,
        ExpressionSyntax? defaultValue,
        SourceRange range,
        bool typeWasInferred = false,
        bool isRest = false)
        : base(SyntaxNodeType.Parameter, range)
    {
        Name = name;
        TypeAnnotation = typeAnnotation;
        TypeWasInferred = typeWasInferred;
        DefaultValue = defaultValue;
        IsRest = isRest;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return TypeAnnotation;
        if (DefaultValue != null) yield return DefaultValue;
    }
}

public sealed class GenericParameterSyntax : SyntaxNode
{
    public string Name { get; }
    public bool IsConst { get; }
    public List<TypeSyntax> Constraints { get; } = new();
    public TypeSyntax? DefaultType { get; set; }

    public GenericParameterSyntax(string name, SourceRange range, bool isConst = false)
        : base(SyntaxNodeType.GenericParameter, range)
    {
        Name = name;
        IsConst = isConst;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var constraint in Constraints) yield return constraint;
        if (DefaultType != null) yield return DefaultType;
    }
}

// Type nodes
public sealed class PrimitiveTypeSyntax : TypeSyntax
{
    public Token TypeKeyword { get; }

    public PrimitiveTypeSyntax(Token typeKeyword, SourceRange range)
        : base(SyntaxNodeType.PrimitiveType, range)
    {
        TypeKeyword = typeKeyword;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class LiteralTypeSyntax : TypeSyntax
{
    public Token LiteralToken { get; }

    public LiteralTypeSyntax(Token literalToken, SourceRange range)
        : base(SyntaxNodeType.LiteralType, range)
    {
        LiteralToken = literalToken;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class NamedTypeSyntax : TypeSyntax
{
    public string Name { get; }
    public List<TypeSyntax> TypeArguments { get; } = new();

    public NamedTypeSyntax(string name, SourceRange range)
        : base(SyntaxNodeType.NamedType, range)
    {
        Name = name;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => TypeArguments;
}

public sealed class ObjectTypeMemberSyntax
{
    public string Name { get; }
    public TypeSyntax Type { get; }
    public bool IsOptional { get; }
    public bool IsReadonly { get; }

    public ObjectTypeMemberSyntax(string name, TypeSyntax type, bool isOptional, bool isReadonly = false)
    {
        Name = name;
        Type = type;
        IsOptional = isOptional;
        IsReadonly = isReadonly;
    }
}

// `[A, B, …]` — fixed-shape tuple type.
public sealed class TupleTypeSyntax : TypeSyntax
{
    public List<TypeSyntax> ElementTypes { get; }

    public TupleTypeSyntax(List<TypeSyntax> elementTypes, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        ElementTypes = elementTypes;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => ElementTypes;
}

// Anonymous structural type: `{ value: T; next?: Node<T> }`
public sealed class ObjectTypeSyntax : TypeSyntax
{
    public List<ObjectTypeMemberSyntax> Members { get; }

    public ObjectTypeSyntax(List<ObjectTypeMemberSyntax> members, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        Members = members;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Members.Select(m => (SyntaxNode)m.Type);
}

public sealed class MappedTypeSyntax : TypeSyntax
{
    public string TypeParameterName { get; }
    public TypeSyntax SourceType { get; }
    public TypeSyntax ValueType { get; }

    public MappedTypeSyntax(string typeParameterName, TypeSyntax sourceType, TypeSyntax valueType, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        TypeParameterName = typeParameterName;
        SourceType = sourceType;
        ValueType = valueType;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return SourceType;
        yield return ValueType;
    }
}

public sealed class FunctionTypeSyntax : TypeSyntax
{
    public List<ParameterSyntax> Parameters { get; }
    public TypeSyntax ReturnType { get; }

    public FunctionTypeSyntax(List<ParameterSyntax> parameters, TypeSyntax returnType, SourceRange range)
        : base(SyntaxNodeType.FunctionType, range)
    {
        Parameters = parameters;
        ReturnType = returnType;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        foreach (var p in Parameters) yield return p;
        yield return ReturnType;
    }
}

// `let a = 1, b = 2` — multiple declarators sharing one statement; binds
// into the CURRENT scope (unlike a block).
public sealed class VariableDeclarationListSyntax : StatementSyntax
{
    public List<VariableDeclarationSyntax> Declarations { get; }

    public VariableDeclarationListSyntax(List<VariableDeclarationSyntax> declarations, SourceRange range)
        : base(SyntaxNodeType.VariableDeclarationList, range)
    {
        Declarations = declarations;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Declarations;
}

// `expr!` — non-null assertion; strips nullability statically, no runtime effect.
public sealed class NonNullAssertionSyntax : ExpressionSyntax
{
    public bool ContinuesChain { get; internal set; }
    public bool IsChainRoot { get; internal set; }
    public ExpressionSyntax Expression { get; }

    public NonNullAssertionSyntax(ExpressionSyntax expression, SourceRange range)
        : base(SyntaxNodeType.AsExpression, range)
    {
        Expression = expression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Expression };
}

// Interpolated segment of a template literal; evaluates its expression and
// stringifies the result.
public sealed class TemplatePartSyntax : ExpressionSyntax
{
    public ExpressionSyntax Expression { get; }
    // A sole interpolation has no synthetic concatenation to stringify it.
    public bool IsStandalone { get; internal set; }

    public TemplatePartSyntax(ExpressionSyntax expression, SourceRange range)
        : base(SyntaxNodeType.LiteralExpression, range)
    {
        Expression = expression;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Expression };
}

// `typeof expr` — evaluates to the JS-style type name string.
public sealed class TypeofExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Operand { get; }

    public TypeofExpressionSyntax(ExpressionSyntax operand, SourceRange range)
        : base(SyntaxNodeType.TypeofExpressionNode, range)
    {
        Operand = operand;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Operand };
}

// `void expr` — evaluates the operand, discards result, returns undefined.
public sealed class VoidExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Operand { get; }

    public VoidExpressionSyntax(ExpressionSyntax operand, SourceRange range)
        : base(SyntaxNodeType.VoidExpression, range)
    {
        Operand = operand;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Operand };
}

// `delete obj.prop` or `delete obj[expr]` — removes a property, returns bool.
public sealed class DeleteExpressionSyntax : ExpressionSyntax
{
    public ExpressionSyntax Operand { get; }

    public DeleteExpressionSyntax(ExpressionSyntax operand, SourceRange range)
        : base(SyntaxNodeType.DeleteExpression, range)
    {
        Operand = operand;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Operand };
}

public sealed class ForOfStatementSyntax : StatementSyntax
{
    public string VariableName { get; }
    public bool IsConst { get; }
    public ExpressionSyntax Iterable { get; }
    public StatementSyntax Body { get; }

    public ForOfStatementSyntax(string variableName, bool isConst, ExpressionSyntax iterable, StatementSyntax body, SourceRange range)
        : base(SyntaxNodeType.ForOfStatement, range)
    {
        VariableName = variableName;
        IsConst = isConst;
        Iterable = iterable;
        Body = body;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Iterable, Body };
}

// Binding patterns are deliberately syntax nodes rather than expressions: an
// array/object on the left of a declaration has l-value semantics and must not
// be evaluated as a runtime literal.
public sealed class BindingElementSyntax : SyntaxNode
{
    public string SourceName { get; }
    public string Name { get; }
    public ExpressionSyntax? DefaultValue { get; }
    public bool IsRest { get; }

    public BindingElementSyntax(string name, ExpressionSyntax? defaultValue, bool isRest, SourceRange range, string? sourceName = null)
        : base(SyntaxNodeType.DestructuringVariableDeclaration, range)
    {
        SourceName = sourceName ?? name;
        Name = name;
        DefaultValue = defaultValue;
        IsRest = isRest;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (DefaultValue != null) yield return DefaultValue;
    }
}

public sealed class DestructuringVariableDeclarationSyntax : StatementSyntax
{
    internal bool IsLet { get; init; }
    public bool IsArray { get; }
    public List<BindingElementSyntax> Elements { get; }
    public ExpressionSyntax? Pattern { get; }
    public ExpressionSyntax? Initializer { get; }
    public bool IsConst { get; }

    public DestructuringVariableDeclarationSyntax(bool isArray, List<BindingElementSyntax> elements,
        ExpressionSyntax? initializer, bool isConst, SourceRange range, ExpressionSyntax? pattern = null)
        : base(SyntaxNodeType.DestructuringVariableDeclaration, range)
    {
        IsArray = isArray;
        Elements = elements;
        Pattern = pattern;
        Initializer = initializer;
        IsConst = isConst;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (Pattern != null) yield return Pattern;
        foreach (var element in Elements) yield return element;
        if (Initializer != null) yield return Initializer;
    }
}

public sealed class LabelledStatementSyntax : StatementSyntax
{
    public string Label { get; }
    public StatementSyntax Statement { get; }

    public LabelledStatementSyntax(string label, StatementSyntax statement, SourceRange range)
        : base(SyntaxNodeType.LabelledStatement, range)
    {
        Label = label;
        Statement = statement;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Statement };
}

// `for (let key in value) { ... }` enumerates the value's own enumerable keys.
// It is deliberately separate from ForOf: the latter consumes an iterator,
// whereas for-in observes property names.
public sealed class ForInStatementSyntax : StatementSyntax
{
    public string VariableName { get; }
    public bool IsConst { get; }
    public ExpressionSyntax Enumerable { get; }
    public StatementSyntax Body { get; }

    public ForInStatementSyntax(string variableName, bool isConst, ExpressionSyntax enumerable, StatementSyntax body, SourceRange range)
        : base(SyntaxNodeType.ForInStatement, range)
    {
        VariableName = variableName;
        IsConst = isConst;
        Enumerable = enumerable;
        Body = body;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { Enumerable, Body };
}

public sealed class ArrayTypeSyntax : TypeSyntax
{
    public TypeSyntax ElementType { get; }
    public bool IsReadonly { get; }

    public ArrayTypeSyntax(TypeSyntax elementType, SourceRange range, bool isReadonly = false)
        : base(SyntaxNodeType.ArrayType, range)
    {
        ElementType = elementType;
        IsReadonly = isReadonly;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { ElementType };
}

public sealed class IndexedAccessTypeSyntax : TypeSyntax
{
    public TypeSyntax ObjectType { get; }
    public TypeSyntax IndexType { get; }

    public IndexedAccessTypeSyntax(TypeSyntax objectType, TypeSyntax indexType, SourceRange range)
        : base(SyntaxNodeType.IndexedAccessType, range)
    {
        ObjectType = objectType;
        IndexType = indexType;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { ObjectType, IndexType };
}

public sealed class KeyofTypeSyntax : TypeSyntax
{
    public TypeSyntax Operand { get; }

    public KeyofTypeSyntax(TypeSyntax operand, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        Operand = operand;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Operand };
}

public sealed class TypeofTypeSyntax : TypeSyntax
{
    public ExpressionSyntax Operand { get; }

    public TypeofTypeSyntax(ExpressionSyntax operand, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        Operand = operand;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { Operand };
}

public sealed class TypePredicateSyntax : TypeSyntax
{
    public string ParameterName { get; }
    public TypeSyntax TargetType { get; }

    public TypePredicateSyntax(string parameterName, TypeSyntax targetType, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        ParameterName = parameterName;
        TargetType = targetType;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { TargetType };
}

public sealed class InferTypeSyntax : TypeSyntax
{
    public string Name { get; }

    public InferTypeSyntax(string name, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        Name = name;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

public sealed class AssertionTypeSyntax : TypeSyntax
{
    public string ParameterName { get; }
    public TypeSyntax? TargetType { get; }

    public AssertionTypeSyntax(string parameterName, TypeSyntax? targetType, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        ParameterName = parameterName;
        TargetType = targetType;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        if (TargetType != null) yield return TargetType;
    }
}

public sealed class MapTypeSyntax : TypeSyntax
{
    public TypeSyntax KeyType { get; }
    public TypeSyntax ValueType { get; }

    public MapTypeSyntax(TypeSyntax keyType, TypeSyntax valueType, SourceRange range)
        : base(SyntaxNodeType.MapType, range)
    {
        KeyType = keyType;
        ValueType = valueType;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new SyntaxNode[] { KeyType, ValueType };
}

public sealed class PromiseTypeSyntax : TypeSyntax
{
    public TypeSyntax ElementType { get; }

    public PromiseTypeSyntax(TypeSyntax elementType, SourceRange range)
        : base(SyntaxNodeType.PromiseType, range)
    {
        ElementType = elementType;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { ElementType };
}

public sealed class NullableTypeSyntax : TypeSyntax
{
    public TypeSyntax ElementType { get; }

    public NullableTypeSyntax(TypeSyntax elementType, SourceRange range)
        : base(SyntaxNodeType.NullableType, range)
    {
        ElementType = elementType;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => new[] { ElementType };
}

public sealed class UnionTypeSyntax : TypeSyntax
{
    public List<TypeSyntax> Types { get; }

    public UnionTypeSyntax(List<TypeSyntax> types, SourceRange range)
        : base(SyntaxNodeType.UnionType, range)
    {
        Types = types;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Types;
}

public sealed class IntersectionTypeSyntax : TypeSyntax
{
    public List<TypeSyntax> Types { get; }

    public IntersectionTypeSyntax(List<TypeSyntax> types, SourceRange range)
        : base(SyntaxNodeType.IntersectionType, range)
    {
        Types = types;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Types;
}

public sealed class ConditionalTypeSyntax : TypeSyntax
{
    public TypeSyntax CheckType { get; }
    public TypeSyntax ExtendsType { get; }
    public TypeSyntax TrueType { get; }
    public TypeSyntax FalseType { get; }

    public ConditionalTypeSyntax(TypeSyntax checkType, TypeSyntax extendsType, TypeSyntax trueType, TypeSyntax falseType, SourceRange range)
        : base(SyntaxNodeType.TypeAnnotation, range)
    {
        CheckType = checkType;
        ExtendsType = extendsType;
        TrueType = trueType;
        FalseType = falseType;
    }

    public override IEnumerable<SyntaxNode> GetChildren()
    {
        yield return CheckType;
        yield return ExtendsType;
        yield return TrueType;
        yield return FalseType;
    }
}

public sealed class NamedImportSyntax : SyntaxNode
{
    public string Name { get; }
    public string? Alias { get; }

    public NamedImportSyntax(string name, string? alias, SourceRange range)
        : base(SyntaxNodeType.NamedImport, range)
    {
        Name = name;
        Alias = alias;
    }

    public override IEnumerable<SyntaxNode> GetChildren() => Enumerable.Empty<SyntaxNode>();
}

internal sealed class TaggedTemplateSyntax : CallExpressionSyntax
{
    internal TaggedTemplateSyntax(ExpressionSyntax tag, List<ExpressionSyntax> arguments, SourceRange range)
        : base(tag, new List<TypeSyntax>(), arguments, range) { }
}

internal sealed class TemplateObjectSyntax : ExpressionSyntax
{
    internal System.Collections.Immutable.ImmutableArray<TemplateSegment> Segments { get; }
    internal TemplateObjectSyntax(System.Collections.Immutable.ImmutableArray<TemplateSegment> segments, SourceRange range)
        : base(SyntaxNodeType.LiteralExpression, range) => Segments = segments;
    public override IEnumerable<SyntaxNode> GetChildren() => Array.Empty<SyntaxNode>();
}

// Optional chain helpers shared by the parser, the binder and tests.
public static class OptionalChain
{
    public static bool IsChainNode(ExpressionSyntax expression) =>
        expression is MemberAccessExpressionSyntax or IndexExpressionSyntax or CallExpressionSyntax or NonNullAssertionSyntax;

    // True for the last link of a chain that contains a `?.`, including a parenthesised chain.
    public static bool IsRoot(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax member => member.IsChainRoot,
        IndexExpressionSyntax index => index.IsChainRoot,
        CallExpressionSyntax call => call.IsChainRoot,
        NonNullAssertionSyntax nonNull => nonNull.IsChainRoot,
        _ => false
    };

    // True when `expression` or a link below it (within the same chain) is a `?.` link.
    public static bool HasOptionalLink(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case MemberAccessExpressionSyntax { IsNullConditional: true }:
                case IndexExpressionSyntax { IsNullConditional: true }:
                case CallExpressionSyntax { IsNullConditional: true }:
                    return true;
                case MemberAccessExpressionSyntax { ContinuesChain: true } member:
                    expression = member.Object;
                    break;
                case IndexExpressionSyntax { ContinuesChain: true } index:
                    expression = index.Object;
                    break;
                case CallExpressionSyntax { ContinuesChain: true } call:
                    expression = call.Callee;
                    break;
                case NonNullAssertionSyntax { ContinuesChain: true } nonNull:
                    expression = nonNull.Expression;
                    break;
                default:
                    return false;
            }
        }
    }

    internal static void MarkRoot(ExpressionSyntax expression)
    {
        switch (expression)
        {
            case MemberAccessExpressionSyntax member: member.IsChainRoot = true; break;
            case IndexExpressionSyntax index: index.IsChainRoot = true; break;
            case CallExpressionSyntax call: call.IsChainRoot = true; break;
            case NonNullAssertionSyntax nonNull: nonNull.IsChainRoot = true; break;
        }
    }
}
