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

    // ---- RT-51 var: a contextual keyword at statement start only ----

    [Fact]
    public void VarDeclarationsParseWithTheVarFlag()
    {
        var (tree, errors) = Parse("function f() { var a = 1, b; var c: number = 2; }");
        Assert.Empty(errors);
        var body = Assert.IsType<BlockStatementSyntax>(Assert.IsType<FunctionDeclarationSyntax>(tree.Members[0]).Body);
        Assert.True(Assert.IsType<VariableDeclarationListSyntax>(body.Statements[0]).Declarations.All(d => d.IsVar));
        Assert.True(Assert.IsType<VariableDeclarationSyntax>(body.Statements[1]).IsVar);
    }

    [Fact]
    public void LetAndConstAreNotVar()
    {
        var (tree, errors) = Parse("let a = 1; const b = 2;");
        Assert.Empty(errors);
        Assert.All(tree.Members, m => Assert.False(Assert.IsType<VariableDeclarationSyntax>(m).IsVar));
    }

    [Fact]
    public void VarStaysAnOrdinaryNameOutsideStatementStart()
    {
        var (_, errors) = Parse("const o = { var: 1, a: 2 };\no.var = 3;\nconst x = o.var + 1;\nclass K { var: number = 1; m() { return this.var; } }");
        Assert.Empty(errors);
    }

    [Fact]
    public void ForVarOfAndInAreDesugaredToAHoistedDeclarator()
    {
        var (tree, errors) = Parse("function f(xs: number[]) { for (var x of xs) { } for (var k in xs) { } }");
        Assert.Empty(errors);
        var body = Assert.IsType<BlockStatementSyntax>(Assert.IsType<FunctionDeclarationSyntax>(tree.Members[0]).Body);
        var forOf = Assert.IsType<ForOfStatementSyntax>(body.Statements[0]);
        var inner = Assert.IsType<BlockStatementSyntax>(forOf.Body);
        Assert.True(Assert.IsType<VariableDeclarationSyntax>(inner.Statements[0]).IsVar);
        Assert.IsType<ForInStatementSyntax>(body.Statements[1]);
    }

    [Fact]
    public void VarDestructuringIsADiagnostic()
    {
        Assert.Contains(Parse("function f() { var [a, b] = [1, 2]; }").Errors, d => d.Message.Contains("'var' destructuring"));
        Assert.Contains(Parse("function f() { var { a } = { a: 1 }; }").Errors, d => d.Message.Contains("'var' destructuring"));
    }

    [Fact]
    public void NoNewTokenKindWasNeeded()
    {
        var tokens = new Lexer("var x = 1;", "t.ts").Tokenize();
        Assert.Equal(TokenKind.Identifier, tokens[0].Kind);
    }
}
