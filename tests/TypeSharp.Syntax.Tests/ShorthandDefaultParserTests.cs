using System.Linq;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-39a: `{ a = 5 }` parses as the same shape as `{ a: x = 5 }` and is only valid in a pattern.
public sealed class ShorthandDefaultParserTests
{
    private static (SourceFileSyntax Tree, List<string> Errors) Parse(string source)
    {
        var parser = new Parser.Parser(new Lexer(source, "s.ts").Tokenize());
        var tree = parser.Parse("s.ts");
        return (tree, parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message).ToList());
    }

    [Fact]
    public void PatternShorthandDefaultIsAnAssignmentProperty()
    {
        var (tree, errors) = Parse("const { a = 5, b } = o;");
        Assert.Empty(errors);
        var declaration = Assert.IsType<DestructuringVariableDeclarationSyntax>(tree.Members[0]);
        var pattern = Assert.IsType<ObjectLiteralExpressionSyntax>(declaration.Pattern);
        var a = Assert.IsType<ObjectPropertySyntax>(pattern.Properties[0]);
        Assert.Equal("a", a.Key);
        var assignment = Assert.IsType<AssignmentExpressionSyntax>(a.Value);
        Assert.Equal("a", Assert.IsType<IdentifierExpressionSyntax>(assignment.Target).Name);
        Assert.Equal(TokenKind.Equals, assignment.OperatorToken.Kind);
        Assert.IsType<IdentifierExpressionSyntax>(Assert.IsType<ObjectPropertySyntax>(pattern.Properties[1]).Value);
    }

    [Theory]
    [InlineData("const o = ({ a = 5 });")]
    [InlineData("f({ a = 5 });")]
    [InlineData("const o = { b: 1, a = 5 };")]
    public void ExpressionPositionReportsOneDiagnosticAtTheEquals(string source)
    {
        var (_, errors) = Parse(source);
        var message = Assert.Single(errors);
        Assert.StartsWith("Invalid shorthand property initializer", message);
    }

    [Theory]
    [InlineData("const { a = 5 } = o;")]
    [InlineData("({ a = 5 } = o);")]
    [InlineData("const f = ({ a = 5, b = 6 }) => a;")]
    [InlineData("function f({ a = 5 }) { return a; }")]
    [InlineData("function f({ a: { b = 1 } = {} }) { return b; }")]
    [InlineData("function g(xs: any) { for (const { a = 9 } of xs) { } }")]
    public void PatternPositionsReportNothing(string source) =>
        Assert.Empty(Parse(source).Errors);
}
