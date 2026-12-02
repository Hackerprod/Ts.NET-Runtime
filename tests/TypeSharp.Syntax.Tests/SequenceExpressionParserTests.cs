using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-51: the comma operator is parsed in for headers, expression statements and parentheses,
// and nowhere a comma already separates arguments, elements, properties or declarators.
public sealed class SequenceExpressionParserTests
{
    private static (SourceFileSyntax Tree, List<Diagnostic> Errors) Parse(string source)
    {
        var parser = new Parser.Parser(new Lexer(source, "p.ts").Tokenize());
        var tree = parser.Parse("p.ts");
        return (tree, parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList());
    }

    private static ForStatementSyntax ParseFor(string header)
    {
        var (tree, errors) = Parse("for (" + header + ") { }");
        Assert.Empty(errors);
        return Assert.IsType<ForStatementSyntax>(Assert.Single(tree.Members));
    }

    [Fact]
    public void UpdateClauseIsASequence()
    {
        var update = Assert.IsType<SequenceExpressionSyntax>(ParseFor("let i = 0, j = 3; i < j; i++, j--").Iterator);
        Assert.Equal(2, update.Expressions.Count);
    }

    [Fact]
    public void ExpressionInitialiserIsAnExpressionStatement()
    {
        var init = Assert.IsType<ExpressionStatementSyntax>(ParseFor("i = 0, j = 5; i < j; i++").Initializer);
        Assert.Equal(2, Assert.IsType<SequenceExpressionSyntax>(init.Expression).Expressions.Count);
        var single = Assert.IsType<ExpressionStatementSyntax>(ParseFor("i = 0; i < 3; i++").Initializer);
        Assert.IsType<AssignmentExpressionSyntax>(single.Expression);
    }

    [Fact]
    public void DeclarationInitialiserKeepsItsDeclarators()
    {
        Assert.IsType<VariableDeclarationListSyntax>(ParseFor("let i = 0, j = 3; i < j; i++").Initializer);
        Assert.IsType<VariableDeclarationListSyntax>(ParseFor("var i = 0, j = 3; i < j; i++").Initializer);
    }

    [Fact]
    public void EmptyClausesStillParse()
    {
        var loop = ParseFor("; ; ");
        Assert.Null(loop.Initializer);
        Assert.Null(loop.Iterator);
    }

    [Fact]
    public void StatementPositionAndParenthesesAreSequences()
    {
        var (tree, errors) = Parse("a = 1, b = 2;\nlet x = (1, 2);");
        Assert.Empty(errors);
        var statement = Assert.IsType<ExpressionStatementSyntax>(tree.Members[0]);
        Assert.IsType<SequenceExpressionSyntax>(statement.Expression);
        var decl = Assert.IsType<VariableDeclarationSyntax>(tree.Members[1]);
        Assert.IsType<SequenceExpressionSyntax>(decl.Initializer);
    }

    [Fact]
    public void ArgumentsElementsAndPropertiesAreNotSequences()
    {
        var (tree, errors) = Parse("f(1, 2);\nconst a = [1, 2];\nconst o = { x: 1, y: 2 };");
        Assert.Empty(errors);
        var call = Assert.IsType<CallExpressionSyntax>(Assert.IsType<ExpressionStatementSyntax>(tree.Members[0]).Expression);
        Assert.Equal(2, call.Arguments.Count);
        Assert.IsType<ArrayLiteralExpressionSyntax>(Assert.IsType<VariableDeclarationSyntax>(tree.Members[1]).Initializer);
    }

    [Fact]
    public void ParenthesisedArrowFunctionsAreUnchanged()
    {
        var (tree, errors) = Parse("const f = (a, b) => a + b;\nconst g = (a: number, b: number = 2) => a;\nconst h = async (a, b) => a;");
        Assert.Empty(errors);
        foreach (var member in tree.Members)
            Assert.IsType<LambdaExpressionSyntax>(Assert.IsType<VariableDeclarationSyntax>(member).Initializer);
    }

    [Fact]
    public void ReturnAndThrowWithACommaRemainUnsupported()
    {
        Assert.NotEmpty(Parse("function f() { return 1, 2; }").Errors);
        Assert.NotEmpty(Parse("function f() { throw 1, 2; }").Errors);
    }
}
