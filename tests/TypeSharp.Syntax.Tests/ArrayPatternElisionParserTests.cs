using TypeSharp.Syntax.Diagnostics;
using TypeSharp.Syntax.SyntaxTree;
using Xunit;

namespace TypeSharp.Syntax.Tests;

// RT-67: elision (`[, b]`, `[a, , c]`) in array destructuring patterns is an OmittedExpressionSyntax
// stored at its source index; plain array literals keep rejecting holes.
public sealed class ArrayPatternElisionParserTests
{
    private static (SourceFileSyntax Tree, List<Diagnostic> Errors) Parse(string source)
    {
        var parser = new Parser.Parser(new Lexer(source, "p.ts").Tokenize());
        var tree = parser.Parse("p.ts");
        return (tree, parser.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList());
    }

    // "id" for a name, "_" for a hole, "..." for a spread, "?" for anything else.
    private static string Shape(ExpressionSyntax? pattern)
    {
        var array = Assert.IsType<ArrayLiteralExpressionSyntax>(pattern);
        return string.Join(",", array.Elements.Select(e => e switch
        {
            OmittedExpressionSyntax => "_",
            IdentifierExpressionSyntax id => id.Name,
            SpreadExpressionSyntax => "...",
            _ => "?"
        }));
    }

    private static string DeclarationShape(string source)
    {
        var (tree, errors) = Parse(source);
        Assert.Empty(errors);
        return Shape(Assert.IsType<DestructuringVariableDeclarationSyntax>(tree.Members[0]).Pattern);
    }

    [Fact]
    public void LeadingMiddleAndMultipleHolesKeepTheirIndexes()
    {
        Assert.Equal("_,b", DeclarationShape("const [, b] = list;"));
        Assert.Equal("a,_,c", DeclarationShape("const [a, , c] = list;"));
        Assert.Equal("_,_,x", DeclarationShape("const [, , x] = list;"));
        Assert.Equal("a,_,_,c", DeclarationShape("const [a, , , c] = list;"));
    }

    [Fact]
    public void TrailingCommaIsNotAHoleButADoubleTrailingCommaIsOne()
    {
        Assert.Equal("a", DeclarationShape("const [a,] = list;"));
        Assert.Equal("a,_", DeclarationShape("const [a, , ] = list;"));
        Assert.Equal("_", DeclarationShape("const [,] = list;"));
        Assert.Equal("_,_", DeclarationShape("const [, , ] = list;"));
    }

    [Fact]
    public void RestAfterAHoleKeepsItsIndex()
    {
        Assert.Equal("_,...", DeclarationShape("const [, ...r] = list;"));
        Assert.Equal("a,_,...", DeclarationShape("const [a, , ...r] = list;"));
    }

    [Fact]
    public void HolesInNestedPatternsAndAroundDefaults()
    {
        var (tree, errors) = Parse("const [, [, y]] = list; const [a = 5, , c = 6] = list;");
        Assert.Empty(errors);
        var outer = Assert.IsType<ArrayLiteralExpressionSyntax>(
            Assert.IsType<DestructuringVariableDeclarationSyntax>(tree.Members[0]).Pattern);
        Assert.IsType<OmittedExpressionSyntax>(outer.Elements[0]);
        Assert.Equal("_,y", Shape(outer.Elements[1]));
        var defaults = Assert.IsType<ArrayLiteralExpressionSyntax>(
            Assert.IsType<DestructuringVariableDeclarationSyntax>(tree.Members[1]).Pattern);
        Assert.Equal(3, defaults.Elements.Count);
        Assert.IsType<AssignmentExpressionSyntax>(defaults.Elements[0]);
        Assert.IsType<OmittedExpressionSyntax>(defaults.Elements[1]);
        Assert.IsType<AssignmentExpressionSyntax>(defaults.Elements[2]);
    }

    [Fact]
    public void AssignmentFormAndParenthesisedAssignmentAcceptHoles()
    {
        var (tree, errors) = Parse("let a: any; let b: any; [, a] = list; ([a, , b] = list);");
        Assert.Empty(errors);
        var first = Assert.IsType<AssignmentExpressionSyntax>(
            Assert.IsType<ExpressionStatementSyntax>(tree.Members[2]).Expression);
        Assert.Equal("_,a", Shape(first.Target));
        var second = Assert.IsType<AssignmentExpressionSyntax>(
            Assert.IsType<ExpressionStatementSyntax>(tree.Members[3]).Expression);
        Assert.Equal("a,_,b", Shape(second.Target));
    }

    [Fact]
    public void ParameterAndForOfHeadPatternsAcceptHoles()
    {
        foreach (var source in new[]
        {
            "function f([, b]: number[]) { return b; }",
            "const g = ([, , c]: number[]) => c;",
            "function f(xs: any) { for (const [, v] of xs) { g(v); } }",
            "const h = (x: number, [, b]: number[]) => b;",
        })
            Assert.Empty(Parse(source).Errors);
    }

    [Fact]
    public void PlainSparseLiteralsKeepTheHistoricalErrorAndColumn()
    {
        foreach (var source in new[]
        {
            "const a = [4, , 7];",
            "const a = [,];",
            "const a = [, 1];",
            "const a = [1, 2, , 3];",
            "f([1, , 2]);",
            "const o = { k: [1, , 2] };",
            "const a = [...[1, , 2]];",
            "const a = c ? [1, , 2] : [];",
            "const a = [1, , 2].map(x => x);",
            "const a = () => [1, , 2];",
            "function f(p = [1, , 2]) { return p; }",
        })
        {
            var (_, errors) = Parse(source);
            var error = Assert.Single(errors);
            Assert.Equal("Unexpected token: Comma ','", error.Message);
        }
        var column = Assert.Single(Parse("const a = [4, , 7];").Errors).Location;
        Assert.Equal(14, column.Offset);
    }

    [Fact]
    public void RightHandSideLiteralOfAPatternIsNotSwallowed()
    {
        foreach (var source in new[]
        {
            "const [a] = [1, , 2];",
            "let a: any; [a] = [1, , 2];",
            "function f() { for (const [a] of [[1, , 2]]) { } }",
        })
            Assert.Single(Parse(source).Errors);
    }
}
