using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-13-a: patterns in for-of headers and parameters are desugared by the parser.
public sealed class PatternDesugarParserTests
{
    private static (SourceFileSyntax Tree, List<string> Errors) Parse(string source)
    {
        var parser = new Parser.Parser(new Lexer(source, "p.ts").Tokenize());
        var tree = parser.Parse("p.ts");
        return (tree, parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Message).ToList());
    }

    private static BlockStatementSyntax FunctionBody(SourceFileSyntax tree) =>
        Assert.IsType<BlockStatementSyntax>(Assert.IsType<FunctionDeclarationSyntax>(tree.Members[0]).Body);

    [Fact]
    public void ForOfPatternBecomesSyntheticVariableAndLeadingDestructuring()
    {
        var (tree, errors) = Parse("function f(xs: any) { for (const [k, v] of xs) { g(k); } }");
        Assert.Empty(errors);
        var loop = Assert.IsType<ForOfStatementSyntax>(FunctionBody(tree).Statements[0]);
        Assert.StartsWith("$of_", loop.VariableName);
        Assert.True(loop.IsConst);
        var wrapper = Assert.IsType<BlockStatementSyntax>(loop.Body);
        var declaration = Assert.IsType<DestructuringVariableDeclarationSyntax>(wrapper.Statements[0]);
        Assert.True(declaration.IsArray);
        Assert.True(declaration.IsConst);
        Assert.Equal(loop.VariableName, Assert.IsType<IdentifierExpressionSyntax>(declaration.Initializer).Name);
        Assert.IsType<BlockStatementSyntax>(wrapper.Statements[1]);
    }

    [Fact]
    public void ForOfLetObjectPatternIsMutable()
    {
        var (tree, errors) = Parse("function f(xs: any) { for (let { a, b } of xs) { } }");
        Assert.Empty(errors);
        var loop = Assert.IsType<ForOfStatementSyntax>(FunctionBody(tree).Statements[0]);
        var declaration = Assert.IsType<DestructuringVariableDeclarationSyntax>(
            Assert.IsType<BlockStatementSyntax>(loop.Body).Statements[0]);
        Assert.False(declaration.IsArray);
        Assert.False(declaration.IsConst);
    }

    [Fact]
    public void PlainForOfAndClassicForAreUnchanged()
    {
        var (tree, errors) = Parse("function f(xs: any) { for (const x of xs) { } for (const [a, b] = xs; ;) { break; } }");
        Assert.Empty(errors);
        var statements = FunctionBody(tree).Statements;
        var plain = Assert.IsType<ForOfStatementSyntax>(statements[0]);
        Assert.Equal("x", plain.VariableName);
        Assert.IsType<ForStatementSyntax>(statements[1]);
    }

    [Fact]
    public void ArrowPatternParameterGetsSyntheticNameAndBlockBody()
    {
        var (tree, errors) = Parse("const g = ([k, v]) => k + v;");
        Assert.Empty(errors);
        var declaration = Assert.IsType<VariableDeclarationSyntax>(tree.Members[0]);
        var lambda = Assert.IsType<LambdaExpressionSyntax>(declaration.Initializer);
        var parameter = Assert.Single(lambda.Parameters);
        Assert.StartsWith("$pat", parameter.Name);
        var body = Assert.IsType<BlockStatementSyntax>(lambda.Body);
        Assert.IsType<DestructuringVariableDeclarationSyntax>(body.Statements[0]);
        Assert.IsType<ReturnStatementSyntax>(body.Statements[1]);
    }

    [Fact]
    public void FunctionDeclarationPatternParameterKeepsOrderAndBody()
    {
        var (tree, errors) = Parse("function f(a: number, [b, c]: number[], { d }: any) { return a; }");
        Assert.Empty(errors);
        var function = Assert.IsType<FunctionDeclarationSyntax>(tree.Members[0]);
        Assert.Equal(3, function.Parameters.Count);
        Assert.Equal("a", function.Parameters[0].Name);
        var body = Assert.IsType<BlockStatementSyntax>(function.Body);
        Assert.IsType<DestructuringVariableDeclarationSyntax>(body.Statements[0]);
        Assert.IsType<DestructuringVariableDeclarationSyntax>(body.Statements[1]);
        Assert.IsType<ReturnStatementSyntax>(body.Statements[2]);
    }

    [Fact]
    public void ParenthesizedArrayAndObjectExpressionsStayExpressions()
    {
        var (tree, errors) = Parse("const a = ([1, 2]).length; const b = ({ n: 1 }).n; const c = ([1, 2]);");
        Assert.Empty(errors);
        Assert.Equal(3, tree.Members.Count);
        Assert.IsNotType<LambdaExpressionSyntax>(Assert.IsType<VariableDeclarationSyntax>(tree.Members[2]).Initializer);
    }
}
