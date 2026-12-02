using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-36: `>>`, `>>>`, `>=` and `>>=` close nested type arguments; in expressions they stay operators.
public sealed class NestedGenericParseTests
{
    [Theory]
    [InlineData("function f(): Promise<Promise<number>> { return null; }")]
    [InlineData("let a: Array<Array<number>> = [[1]];")]
    [InlineData("let a: Record<string, Array<number>> = {};")]
    [InlineData("let a: Map<string, Set<number>> = null;")]
    [InlineData("let a: Record<string, (r: Req) => Promise<Res>> = {};")]
    [InlineData("let a: A<B<C<D>>> = null;")]
    [InlineData("let x: Array<Array<number>>= [[1]];")]
    [InlineData("let x: Array<Array<Array<number>>>= [[[1]]];")]
    [InlineData("let x: Array<Array<number>>\n= [[1]];")]
    [InlineData("const m = new Map<string, Map<string, number>>();")]
    [InlineData("function h<T extends Array<Array<number>>>(x: T): T { return x; }")]
    [InlineData("class C<T = Array<number>> {}")]
    [InlineData("class C<T extends Array<Array<number>>> {}")]
    [InlineData("interface C extends B<Array<number>> { }")]
    [InlineData("type A = Array<Array<number>>;")]
    [InlineData("const f = <T,>(x: T): Promise<Array<Array<T>>> => null;")]
    [InlineData("const f = <T extends Array<number>>(x: T) => x;")]
    public void NestedClosersParseWithoutDiagnostics(string source)
    {
        var (_, diagnostics) = Parse(source);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void TypeArgumentsAreNestedCorrectly()
    {
        var (members, diagnostics) = Parse("let a: Array<Array<Array<number>>>= null;");
        Assert.Empty(diagnostics);
        var type = Assert.IsType<NamedTypeSyntax>(Assert.IsType<VariableDeclarationSyntax>(members[0]).TypeAnnotation);
        var depth = 0;
        while (type.TypeArguments[0] is NamedTypeSyntax next) { type = next; depth++; }
        Assert.Equal(2, depth);
        Assert.IsType<PrimitiveTypeSyntax>(type.TypeArguments[0]);
    }

    [Theory]
    [InlineData("a < b >> c;", "(a < (b >> c))")]
    [InlineData("a < b >>> c;", "(a < (b >>> c))")]
    [InlineData("a >> c;", "(a >> c)")]
    [InlineData("a >= c;", "(a >= c)")]
    [InlineData("a < b >= c;", "((a < b) >= c)")]
    [InlineData("a < b >> c, a < b >>> c;", null)]
    [InlineData("g<Array<Array<number>>>(x) < 3 >> 1;", "(g<1>(x) < (3 >> 1))")]
    [InlineData("g<Array<number>>(x);", "g<1>(x)")]
    [InlineData("a < g<Array<Array<number>>>(x) >> 1;", "(a < (g<1>(x) >> 1))")]
    [InlineData("f2(a < b, c >> d);", "f2((a < b), (c >> d))")]
    [InlineData("y >>= 2;", "(y >>= 2)")]
    public void ExpressionOperatorsAreNotCorrupted(string source, string? expected)
    {
        var (members, diagnostics) = Parse(source);
        if (expected is null) { Assert.NotEmpty(members); return; }
        Assert.Empty(diagnostics);
        Assert.Equal(expected, Dump(Assert.IsType<ExpressionStatementSyntax>(members[0]).Expression));
    }

    // A committed split (inside the arrow parameter type) followed by an outer tentative parse that is rewound
    // must leave the later `>>` of the body as a shift.
    [Fact]
    public void CommittedSplitThenOuterRestoreKeepsShift()
    {
        var (members, diagnostics) = Parse("const f = <T,>(x: T) => (y: Array<Array<number>>) => y < 1 >> 2;");
        Assert.Empty(diagnostics);
        var outer = Assert.IsType<LambdaExpressionSyntax>(Assert.IsType<VariableDeclarationSyntax>(members[0]).Initializer);
        var inner = Assert.IsType<LambdaExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(outer.Body).Value);
        Assert.Equal("(y < (1 >> 2))", Dump(inner.Body));
    }

    [Fact]
    public void ArrowAfterCommittedSplitInsideCallArgument()
    {
        var (members, diagnostics) = Parse("h(g<Array<Array<number>>>(x) < 3 >> 1, (y: Array<Array<number>>) => y < 1 >> 2);");
        Assert.Empty(diagnostics);
        Assert.Equal("h((g<1>(x) < (3 >> 1)), <arrow>)", Dump(Assert.IsType<ExpressionStatementSyntax>(members[0]).Expression));
    }

    [Fact]
    public void ParsingTheSameTextTwiceIsStable()
    {
        const string source = "a < b >> c; let z: Array<Array<number>> = null; a < b >>> c;";
        var first = Parse(source);
        var second = Parse(source);
        Assert.Empty(first.Item2);
        Assert.Equal(first.Item1.Count, second.Item1.Count);
    }

    [Fact]
    public void UnbalancedCloserIsExactlyOneDiagnostic()
    {
        var (_, diagnostics) = Parse("let x: A<B<number>>> = null;");
        Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostics[0].Severity);
    }

    [Fact]
    public void UnbalancedOpenerTerminates()
    {
        var (_, diagnostics) = Parse("let x: A<B<number> = null;");
        Assert.NotEmpty(diagnostics);
    }

    // Known gaps that are not part of RT-36 (documented in docs/typing-rt36-38.md): they keep failing.
    [Fact]
    public void FatArrowAfterTypeCloserIsStillAGap()
    {
        var (_, diagnostics) = Parse("const f = (x: number): Array<number>=> [x];");
        Assert.NotEmpty(diagnostics);
    }

    [Fact]
    public void UnsignedShiftAssignIsStillAGap()
    {
        var (_, diagnostics) = Parse("let z = 8; z >>>= 1;");
        Assert.NotEmpty(diagnostics);
    }

    private static string Dump(SyntaxNode node) => node switch
    {
        BinaryExpressionSyntax b => $"({Dump(b.Left)} {b.OperatorToken.Text} {Dump(b.Right)})",
        AssignmentExpressionSyntax a => $"({Dump(a.Target)} {a.OperatorToken.Text} {Dump(a.Value)})",
        ReturnStatementSyntax r => Dump(r.Value!),
        IdentifierExpressionSyntax i => i.Name,
        LiteralExpressionSyntax l => l.Token.Text,
        CallExpressionSyntax c => $"{Dump(c.Callee)}{(c.TypeArguments.Count > 0 ? "<" + c.TypeArguments.Count + ">" : "")}({string.Join(", ", c.Arguments.Select(Dump))})",
        LambdaExpressionSyntax => "<arrow>",
        _ => node.GetType().Name,
    };

    private static (List<SyntaxNode>, List<Diagnostic>) Parse(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new Lexer(source, "t.ts").Tokenize());
        return (parser.Parse("t.ts").Members, parser.Diagnostics);
    }
}
