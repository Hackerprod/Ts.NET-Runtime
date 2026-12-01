using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Diagnostics;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Parser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.Tests;

public sealed class ContextualTupleLiteralTests
{
    [Fact]
    public void ContextualCellsRunOnceInSourceOrder()
    {
        Assert.Equal("x2y4", Run("""
            let count = 0;
            function tag(value: string): string { count++; return value; }
            function next(): number { count++; return count; }
            export function main(): string {
                const rows: [string, number][] = [[tag("x"), next()], [tag("y"), next()]];
                return rows[0][0] + rows[0][1] + rows[1][0] + rows[1][1];
            }
            """));
    }

    [Fact]
    public void NestedSlotsAndOuterArraySpreadKeepTheirOwnContext()
    {
        Assert.Equal("cd", Run("""
            function seed(): [[string, number], string][] { return [[["a", 2], "b"]]; }
            export function main(): string {
                const rows: [[string, number], string][] = [...seed(), [["c", 4], "d"]];
                const n: number = rows[1][0][1];
                return n === 4 ? rows[1][0][0] + rows[1][1] : "wrong";
            }
            """));
    }

    [Fact]
    public void NestedArityErrorPointsOnlyToTheShortTuple()
    {
        const string source = """const pairs: [[string, number], string][] = [[["a"], "z"]];""";
        var d = Assert.Single(Diagnostics(source));
        Assert.Equal("Tuple literal arity mismatch: expected 2, got 1", d.Message);
        Assert.Equal(source.IndexOf("[\"a\"]", StringComparison.Ordinal), d.Location.Offset);
    }

    [Fact]
    public void WidenedStringDoesNotProveASingletonAndPointsToTheCell()
    {
        const string source = """function row(val: string): ["yes", number] { return [val, 8]; }""";
        var d = Assert.Single(Diagnostics(source));
        Assert.Equal("Tuple position 1 has type 'string', expected ''yes''", d.Message);
        Assert.Equal(source.LastIndexOf("val", StringComparison.Ordinal), d.Location.Offset);
    }

    [Fact]
    public void SingletonPositionPreservesAnyAndBottomAssignment()
    {
        Assert.Equal("yes", Run("""
            function bottom(value: never): ["yes"] { return [value]; }
            function pick(value: any): ["yes"] { return [value]; }
            export function main(): string { return pick("yes")[0]; }
            """));
    }

    [Fact]
    public void ImmediateTupleSpreadKeepsLegacyDiagnosticsThroughTwoEdges()
    {
        var diagnostics = Diagnostics("""
            function collect(parts: [string]): [string, string[][]] {
                return [...parts, [["cell"]]];
            }
            """);
        Assert.Contains(diagnostics, d => d.Message == "Array element 1 has type ''cell'', expected '[string, string[][]]'");
        Assert.DoesNotContain(diagnostics, d => d.Message.StartsWith("Tuple ", StringComparison.Ordinal));
    }

    private static string Run(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(image);
        return Assert.IsType<TsStringValue>(new Interpreter().Execute(image, "main")).Value;
    }

    private static IReadOnlyList<Diagnostic> Diagnostics(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        return binder.Diagnostics.All;
    }
}
