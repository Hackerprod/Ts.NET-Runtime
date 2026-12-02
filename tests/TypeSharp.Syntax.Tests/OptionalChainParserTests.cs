using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-11: the parser marks which links belong to the same optional chain and where the chain ends.
public sealed class OptionalChainParserTests
{
    private const string AssignmentError = "The left-hand side of an assignment cannot be an optional chain";

    private static (ExpressionSyntax Expression, List<string> Errors) ParseExpression(string source)
    {
        var parser = new Parser.Parser(new Lexer(source + ";", "chain.ts").Tokenize());
        var tree = parser.Parse("chain.ts");
        var errors = parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message).ToList();
        var statement = Assert.IsType<ExpressionStatementSyntax>(tree.Members[0]);
        return (statement.Expression, errors);
    }

    private static List<string> Errors(string source) => ParseExpression(source).Errors;

    [Fact]
    public void ChainRootIsTheLastLinkAndLinksAfterTheFirstOptionalOneContinueIt()
    {
        var (expression, errors) = ParseExpression("a.x?.b.c.d(1)");
        Assert.Empty(errors);
        var call = Assert.IsType<CallExpressionSyntax>(expression);
        Assert.True(call.IsChainRoot);
        Assert.True(call.ContinuesChain);
        var d = Assert.IsType<MemberAccessExpressionSyntax>(call.Callee);
        var c = Assert.IsType<MemberAccessExpressionSyntax>(d.Object);
        var b = Assert.IsType<MemberAccessExpressionSyntax>(c.Object);
        Assert.False(d.IsChainRoot);
        Assert.True(d.ContinuesChain);
        Assert.True(c.ContinuesChain);
        Assert.True(b.IsNullConditional);
        Assert.False(b.ContinuesChain); // the first `?.` link reads from the plain head `a.x`
        var head = Assert.IsType<MemberAccessExpressionSyntax>(b.Object);
        Assert.False(head.ContinuesChain);
        Assert.False(head.IsChainRoot);
        Assert.True(OptionalChain.HasOptionalLink(call));
        Assert.False(OptionalChain.HasOptionalLink(head));
    }

    [Fact]
    public void PlainPostfixSequenceIsNotAChain()
    {
        var (expression, errors) = ParseExpression("a.b[0].c()");
        Assert.Empty(errors);
        var call = Assert.IsType<CallExpressionSyntax>(expression);
        Assert.False(call.IsChainRoot);
        Assert.False(call.ContinuesChain);
        Assert.False(OptionalChain.HasOptionalLink(call));
    }

    [Fact]
    public void ParenthesisedChainEndsTheChain()
    {
        var (expression, errors) = ParseExpression("(a?.b).c");
        Assert.Empty(errors);
        var outer = Assert.IsType<MemberAccessExpressionSyntax>(expression);
        Assert.False(outer.ContinuesChain);
        Assert.False(outer.IsChainRoot);
        Assert.False(OptionalChain.HasOptionalLink(outer));
        var inner = Assert.IsType<MemberAccessExpressionSyntax>(outer.Object);
        Assert.True(inner.IsChainRoot);
        Assert.True(inner.IsNullConditional);
    }

    [Fact]
    public void SecondOptionalLinkAfterParenthesesStartsANewChain()
    {
        var (expression, errors) = ParseExpression("(a?.b)?.c.d");
        Assert.Empty(errors);
        var d = Assert.IsType<MemberAccessExpressionSyntax>(expression);
        var c = Assert.IsType<MemberAccessExpressionSyntax>(d.Object);
        Assert.True(d.IsChainRoot && d.ContinuesChain);
        Assert.True(c.IsNullConditional);
        Assert.False(c.ContinuesChain); // its object `(a?.b)` is a separate chain
        Assert.True(Assert.IsType<MemberAccessExpressionSyntax>(c.Object).IsChainRoot);
    }

    [Fact]
    public void NonNullAssertionStaysInTheChain()
    {
        var (expression, errors) = ParseExpression("a?.b!.c");
        Assert.Empty(errors);
        var c = Assert.IsType<MemberAccessExpressionSyntax>(expression);
        var bang = Assert.IsType<NonNullAssertionSyntax>(c.Object);
        Assert.True(c.IsChainRoot && c.ContinuesChain);
        Assert.True(bang.ContinuesChain);
        Assert.False(bang.IsChainRoot);

        var (last, _) = ParseExpression("a?.b!");
        var root = Assert.IsType<NonNullAssertionSyntax>(last);
        Assert.True(root.IsChainRoot);
    }

    [Fact]
    public void IndexAndCallLinksCarryTheFlags()
    {
        var (expression, errors) = ParseExpression("a?.[i].x?.(y)[z]");
        Assert.Empty(errors);
        var z = Assert.IsType<IndexExpressionSyntax>(expression);
        Assert.True(z.IsChainRoot && z.ContinuesChain);
        var call = Assert.IsType<CallExpressionSyntax>(z.Object);
        Assert.True(call.IsNullConditional && call.ContinuesChain);
        var x = Assert.IsType<MemberAccessExpressionSyntax>(call.Callee);
        var index = Assert.IsType<IndexExpressionSyntax>(x.Object);
        Assert.True(index.IsNullConditional);
        Assert.False(index.ContinuesChain);
    }

    [Theory]
    [InlineData("l?.v = 2")]
    [InlineData("l?.v += 1")]
    [InlineData("l?.[0] = 1")]
    [InlineData("l?.a.b = 1")]
    [InlineData("l?.v++")]
    [InlineData("++l?.v")]
    [InlineData("--l?.a.b")]
    [InlineData("[l?.v] = xs")]
    [InlineData("({ p: l?.v } = o)")]
    [InlineData("[...l?.v] = xs")]
    public void AssigningToAnOptionalChainIsExactlyOneParseError(string source)
    {
        var errors = Errors(source);
        Assert.Equal([AssignmentError], errors);
    }

    [Theory]
    [InlineData("x = l?.v")]
    [InlineData("l.v = 2")]
    [InlineData("l.a?.b")]
    [InlineData("l?.v != 1")]
    [InlineData("(l?.v) + 1")]
    [InlineData("delete l?.v")]
    [InlineData("delete l?.a.b")]
    [InlineData("typeof l?.v")]
    [InlineData("l?.v ?? 3")]
    [InlineData("foo(l?.v, l?.[0], l?.m())")]
    public void ReadingAnOptionalChainIsNotAnError(string source) => Assert.Empty(Errors(source));

    [Fact]
    public void NewOnAnOptionalChainIsExactlyOneParseError()
    {
        Assert.Equal(["Invalid optional chain from new expression"], Errors("new a?.b()"));
    }

    [Fact]
    public void TaggedTemplateOnAnOptionalChainIsAParseErrorButNotOnAParenthesisedOne()
    {
        Assert.Equal(["Tagged template cannot follow an ungrouped optional chain"], Errors("a?.b`x`"));
        Assert.Empty(Errors("(a?.b)`x`"));
    }
}
