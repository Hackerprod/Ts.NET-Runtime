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

public sealed class AnnotatedOptionalArrowParameterTests
{
    private const string FileName = "annotated-optional-arrow.ts";

    [Fact]
    public void ExecutesOptionalArrowCallsWithPreservedDefaults()
    {
        foreach (var declaration in new[]
        {
            "const f = (x?: number) => x ?? 5;",
            "const f = (x?: number): number => x ?? 5;",
            "const f = (x: number?): number => x ?? 5;",
            "function f(x?: number): number { return x ?? 5; }",
        })
            Assert.Equal("5,5,0,7,5", Run(declaration + """

                export function main(): string {
                    const a: number = f();
                    return "" + a + "," + f(undefined) + "," + f(0) + "," + f(7) + "," + f(null);
                }
                """));

        foreach (var declaration in new[]
        {
            "const f = (x?: number = 9): number => x ?? 5;",
            "const f = (x: number? = 9): number => x ?? 5;",
            "function f(x?: number = 9): number { return x ?? 5; }",
        })
            Assert.Equal("9,9,0,7", Run(declaration + """

                export function main(): string {
                    return "" + f() + "," + f(undefined) + "," + f(0) + "," + f(7);
                }
                """));

        Assert.Equal("6,6,1,8", Run("""
            const f = (a: number, x?: number,): number => a + (x ?? 5);
            export function main(): string {
                return "" + f(1) + "," + f(1, undefined) + "," + f(1, 0) + "," + f(1, 7);
            }
            """));
        Assert.Equal("0,7,9", Run("""
            const f = (x: number): number => x;
            const g = (x: number = 9): number => x;
            export function main(): string { return "" + f(0) + "," + f(7) + "," + g(); }
            """));
    }

    [Fact]
    public void RetainsTypedCallAndResultDiagnostics()
    {
        foreach (string parameter in new[] { "x?: number", "x: number?" })
        {
            string prefix = $"const f = ({parameter}): number => x ?? 5;\n";
            CheckDiagnostic(prefix + "f(\"bad\");", 1,
                "Argument 1: cannot assign ''bad'' to parameter 'x' of type 'number?'");
            CheckDiagnostic(prefix + "const result: string = f(7); console.log(result);", 1,
                "Type mismatch: cannot assign number to string");
            CheckDiagnostic(prefix + "f(1, 2);", 1,
                "Expected between 0 and 1 argument(s) but got 2");
        }

        const string required = "const f = (x: number): number => x ?? 5;\n";
        CheckDiagnostic(required + "f();", 1, "Expected 1 argument(s) but got 0");
        CheckDiagnostic(required + "f(undefined);", 1,
            "Argument 1: cannot assign 'undefined' to parameter 'x' of type 'number'");
        CheckDiagnostic(required + "f(null);", 1,
            "Argument 1: cannot assign 'null' to parameter 'x' of type 'number'");
    }

    private static void CheckDiagnostic(string source, int column, string message)
    {
        var (_, binder) = Bind(source);
        var diagnostic = Assert.Single(binder.Diagnostics.All);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(message, diagnostic.Message);
        Assert.Equal(FileName, diagnostic.Location.Source);
        Assert.Equal(2, diagnostic.Location.Line);
        Assert.Equal(column, diagnostic.Location.Column);
    }

    private static string Run(string source)
    {
        var (tree, binder) = Bind(source);
        Assert.Empty(binder.Diagnostics.All);
        var image = BytecodeCompiler.Compile(new IRGenerator().Generate(tree));
        BytecodeVerifier.Verify(image);
        return Assert.IsType<TsStringValue>(new Interpreter().Execute(image, "main")).Value;
    }

    private static (TypeSharp.Semantics.Binder.BoundSourceFile, Binder) Bind(string source)
    {
        var parser = new Parser(new Lexer(source, FileName).Tokenize());
        var syntax = parser.Parse(FileName);
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        return (binder.Bind(syntax), binder);
    }
}
