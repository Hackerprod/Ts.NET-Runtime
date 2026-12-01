using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;
using SyntaxParser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.Syntax.Tests;

public sealed class AnnotatedOptionalArrowParameterTests
{
    private const string FileName = "annotated-optional-arrow.ts";

    [Fact]
    public void ParsesExplicitOptionalAnnotationWithoutDoubleWrapping()
    {
        const string source = """
            const marker = (x?: number) => x;
            const both = (x?: number?) => x;
            const suffix = (x: number?) => x;
            const plain = (x: number, y: number = 9) => x;
            """;
        var (tree, diagnostics) = Parse(source);
        Assert.Empty(diagnostics);
        var types = new List<NullableTypeSyntax>();
        var offsets = new List<int>();
        for (int offset = source.IndexOf("number", StringComparison.Ordinal);
             offset >= 0; offset = source.IndexOf("number", offset + 6, StringComparison.Ordinal))
            offsets.Add(offset);
        Assert.Equal(5, offsets.Count);

        foreach (var (name, index) in new[] { ("marker", 0), ("both", 1), ("suffix", 2) })
        {
            var parameter = Assert.Single(Arrow(tree, name).Parameters);
            Assert.Equal("x", parameter.Name);
            Assert.False(parameter.TypeWasInferred);
            Assert.Null(parameter.DefaultValue);
            var nullable = Assert.IsType<NullableTypeSyntax>(parameter.TypeAnnotation);
            CheckNumber(nullable.ElementType, offsets[index]);
            CheckRange(nullable.Range, offsets[index], offsets[index] + (index == 0 ? 0 : "number".Length));
            types.Add(nullable);
        }
        Assert.Equal(types[2].Range.End.Offset - types[2].Range.Start.Offset,
            types[1].Range.End.Offset - types[1].Range.Start.Offset);

        var plain = Arrow(tree, "plain").Parameters;
        Assert.Equal(2, plain.Count);
        Assert.Equal("x", plain[0].Name);
        Assert.False(plain[0].TypeWasInferred);
        CheckNumber(plain[0].TypeAnnotation, offsets[3]);
        Assert.Null(plain[0].DefaultValue);
        Assert.Equal("y", plain[1].Name);
        Assert.False(plain[1].TypeWasInferred);
        CheckNumber(plain[1].TypeAnnotation, offsets[4]);
        CheckInteger(plain[1].DefaultValue, 9);
    }

    [Fact]
    public void ConditionalAndMalformedFormsKeepRollbackAndRecovery()
    {
        var (tree, diagnostics) = Parse("const ordinary = (x ? 1 : 9); const nested = (x ? (false ? 3 : 6) : 2);");
        Assert.Empty(diagnostics);
        var ordinary = Assert.IsType<ConditionalExpressionSyntax>(Declaration(tree, "ordinary").Initializer);
        Assert.Equal("x", Assert.IsType<IdentifierExpressionSyntax>(ordinary.Condition).Name);
        CheckInteger(ordinary.WhenTrue, 1);
        CheckInteger(ordinary.WhenFalse, 9);
        var nested = Assert.IsType<ConditionalExpressionSyntax>(Declaration(tree, "nested").Initializer);
        Assert.Equal("x", Assert.IsType<IdentifierExpressionSyntax>(nested.Condition).Name);
        var inner = Assert.IsType<ConditionalExpressionSyntax>(nested.WhenTrue);
        Assert.Equal(TokenKind.FalseLiteral, Assert.IsType<LiteralExpressionSyntax>(inner.Condition).Token.Kind);
        CheckInteger(inner.WhenTrue, 3);
        CheckInteger(inner.WhenFalse, 6);
        CheckInteger(nested.WhenFalse, 2);

        CheckMalformed("(x?: number)",
            ("Unexpected token: Colon ':'", 14),
            ("Expected Colon, got NumberKeyword 'number'", 16));
        CheckMalformed("(x?:)",
            ("Unexpected token: Colon ':'", 14),
            ("Expected Colon, got CloseParen ')'", 15),
            ("Unexpected token: CloseParen ')'", 15),
            ("Expected CloseParen, got Semicolon ';'", 16));
        CheckMalformed("(x?) => 7",
            ("Unexpected token: CloseParen ')'", 14),
            ("Expected Colon, got FatArrow '=>'", 16),
            ("Unexpected token: FatArrow '=>'", 16),
            ("Expected CloseParen, got IntegerLiteral '7'", 19));

        var (missingType, missingTypeDiagnostics) =
            Parse("const f = (x?:) => 7;\nexport function main(): number { return 17; }");
        Assert.Contains(missingTypeDiagnostics, d => d.Severity == DiagnosticSeverity.Error &&
            d.Location.Source == FileName && d.Location.Line == 1 && d.Location.Column == 15 &&
            d.Message.Contains("CloseParen", StringComparison.Ordinal));
        CheckFollowingMain(missingType);
    }

    private static void CheckMalformed(string expression, params (string Message, int Column)[] expected)
    {
        var (tree, diagnostics) = Parse($"const f = {expression};\nexport function main(): number {{ return 17; }}");
        Assert.Equal(expected, diagnostics.Select(d => (d.Message, d.Location.Column)));
        Assert.All(diagnostics, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Equal(FileName, d.Location.Source);
            Assert.Equal(1, d.Location.Line);
        });
        Assert.DoesNotContain(Descendants(Declaration(tree, "f")), node => node is LambdaExpressionSyntax);
        CheckFollowingMain(tree);
    }

    private static IEnumerable<SyntaxNode> Descendants(SyntaxNode node) =>
        node.GetChildren().SelectMany(child => new[] { child }.Concat(Descendants(child)));

    private static void CheckFollowingMain(SourceFileSyntax tree)
    {
        var main = Assert.Single(tree.Members.OfType<FunctionDeclarationSyntax>());
        Assert.Equal("main", main.Name);
        var body = Assert.IsType<BlockStatementSyntax>(main.Body);
        CheckInteger(Assert.IsType<ReturnStatementSyntax>(Assert.Single(body.Statements)).Value, 17);
    }

    private static (SourceFileSyntax Tree, IReadOnlyList<Diagnostic> Diagnostics) Parse(string source)
    {
        var parser = new SyntaxParser(new Lexer(source, FileName).Tokenize());
        return (parser.Parse(FileName), parser.Diagnostics);
    }

    private static VariableDeclarationSyntax Declaration(SourceFileSyntax tree, string name) =>
        Assert.Single(tree.Members.OfType<VariableDeclarationSyntax>(), declaration => declaration.Name == name);

    private static LambdaExpressionSyntax Arrow(SourceFileSyntax tree, string name) =>
        Assert.IsType<LambdaExpressionSyntax>(Declaration(tree, name).Initializer);

    private static void CheckInteger(ExpressionSyntax? expression, long value)
    {
        var literal = Assert.IsType<LiteralExpressionSyntax>(expression);
        Assert.Equal(TokenKind.IntegerLiteral, literal.Token.Kind);
        Assert.Equal(value, Assert.IsType<long>(literal.Token.Value));
    }

    private static void CheckNumber(TypeSyntax type, int offset)
    {
        var number = Assert.IsType<PrimitiveTypeSyntax>(type);
        Assert.Equal(TokenKind.NumberKeyword, number.TypeKeyword.Kind);
        Assert.Equal("number", number.TypeKeyword.Text);
        CheckRange(number.Range, offset, offset);
    }

    private static void CheckRange(SourceRange range, int start, int end)
    {
        Assert.Equal(FileName, range.Start.Source);
        Assert.Equal(FileName, range.End.Source);
        Assert.Equal(start, range.Start.Offset);
        Assert.Equal(end, range.End.Offset);
    }
}
