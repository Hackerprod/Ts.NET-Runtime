using TypeSharp.IR;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

internal static class UriTestHarness
{
    // Compile with zero diagnostics, verify and run `main`.
    internal static TsValue? Execute(string source, TsValue[]? args = null)
    {
        var tokens = new Lexer(source).Tokenize();
        Assert.DoesNotContain(tokens, token => token.Kind == TokenKind.Error);
        var parser = new Parser(tokens);
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var ir = new IRGenerator().Generate(bound);
        var module = BytecodeCompiler.Compile(ir);
        BytecodeVerifier.Verify(module);
        return new Vm().Execute(module, "main", args);
    }

    internal static string Text(string body, params string[] inputs)
    {
        string parameters = string.Join(", ", inputs.Select((_, i) => i == 0 ? "input: string" : $"input{i}: string"));
        var v = Execute($"function main({parameters}): any {{ {body} }}", inputs.Select(TsValue.FromString).ToArray());
        return Assert.IsType<TsStringValue>(v).Value;
    }

    internal static string Program(string source) => Assert.IsType<TsStringValue>(Execute(source)).Value;

    internal static string Run(string body) => Program($"function main(): any {{ {body} }}");

    internal static string Catch(string expr) =>
        $"try {{ {expr}; return 'no'; }} catch (e: any) {{ return e.name + '|' + e.message; }}";
}
