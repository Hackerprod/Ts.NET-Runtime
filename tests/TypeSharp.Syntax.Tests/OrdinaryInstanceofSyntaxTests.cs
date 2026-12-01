using TypeSharp.Syntax.Parser;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

public sealed class OrdinaryInstanceofSyntaxTests
{
    [Fact]
    public void ParsesInstanceofAtRelationalPrecedence()
    {
        var (file, parser) = Parse("a << b instanceof\n C === flag && 'key' in obj;");
        Assert.Empty(parser.Diagnostics);
        var and = Op(Assert.IsType<ExpressionStatementSyntax>(Assert.Single(file.Members)).Expression, TokenKind.AmpersandAmpersand);
        var equality = Op(and.Left, TokenKind.TripleEquals);
        var test = Op(equality.Left, TokenKind.InstanceofKeyword);
        Op(test.Left, TokenKind.ShiftLeft);
        Assert.Equal("instanceof", test.OperatorToken.Text);
        Assert.Equal(1, test.OperatorToken.Location.Line);
        Assert.Equal("C", Assert.IsType<IdentifierExpressionSyntax>(test.Right).Name);
        Op(and.Right, TokenKind.InKeyword);
        var (_, incomplete) = Parse("a instanceof;");
        Assert.NotEmpty(incomplete.Diagnostics);
    }

    [Fact]
    public void RetainsOrdinaryIdentifierAndPropertySpelling()
    {
        const string source = """
            function instanceof(value: number): number { return value; }
            const item = { instanceof: "instanceof", Instanceof: 3 };
            item.instanceof
            instanceof(4);
            item.Instanceof /* start
            end */ instanceof(5);
            item instanceof Item;
            """;
        Assert.All(new Lexer(source, "sample.ts").Tokenize().Where(t => t.Text == "instanceof" && t.Kind != TokenKind.StringLiteral),
            token => Assert.Equal(TokenKind.Identifier, token.Kind));
        var (file, parser) = Parse(source);
        Assert.Empty(parser.Diagnostics);
        Assert.Equal(7, file.Members.Count);
        Assert.Equal("instanceof", Assert.IsType<FunctionDeclarationSyntax>(file.Members[0]).Name);
        var values = Assert.IsType<ObjectLiteralExpressionSyntax>(
            Assert.IsType<VariableDeclarationSyntax>(file.Members[1]).Initializer);
        Assert.Equal(new[] { "instanceof", "Instanceof" }, values.Properties.Select(p => p.Key));
        foreach (int offset in new[] { 2, 4 })
        {
            Assert.IsType<MemberAccessExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(file.Members[offset]).Expression);
            var call = Assert.IsType<CallExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(file.Members[offset + 1]).Expression);
            Assert.Equal("instanceof", Assert.IsType<IdentifierExpressionSyntax>(call.Callee).Name);
        }
        Op(Assert.IsType<ExpressionStatementSyntax>(file.Members[6]).Expression, TokenKind.InstanceofKeyword);
    }

    private static BinaryExpressionSyntax Op(ExpressionSyntax operand, TokenKind expected)
    {
        var op = Assert.IsType<BinaryExpressionSyntax>(operand);
        Assert.Equal(expected, op.OperatorToken.Kind);
        return op;
    }

    private static (SourceFileSyntax, global::TypeSharp.Syntax.Parser.Parser) Parse(string text)
    {
        const string path = "sample.ts";
        var parser = new global::TypeSharp.Syntax.Parser.Parser(new Lexer(text, path).Tokenize());
        return (parser.Parse(path), parser);
    }
}
