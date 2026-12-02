using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// RT-13-d: object spread and rest copy in JS key order (array indices first) and a spread
// result keeps its ordered-key view instead of dropping it.
public sealed class SpreadOrderTests
{
    private static string Run(string body, bool selectNatives)
    {
        // `Object.keys` anywhere in the image selects the ordered-key tracking.
        string marker = selectNatives ? "function marker(): any { return Object.keys({}); }\n" : "";
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(marker + body).Tokenize());
        var program = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(program);
        Assert.False(binder.Diagnostics.HasErrors, string.Join("; ", binder.Diagnostics.All));
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return Assert.IsType<TsStringValue>(new Vm().Execute(module, "main")).Value;
    }

    private const string Order = """
        function main(): string {
            const a: any = { z: 1, 1: 5, y: 2, 0: 7 };
            const s: any = { ...a, b: 2, 3: 9 };
            const { y, ...rest } = a;
            const fromArray: any = { ...["p", "q"] };
            const keysOf: string[] = [];
            for (const k in s) keysOf.push(k);
            return JSON.stringify(s) + "|" + JSON.stringify(rest) + "|" + JSON.stringify(fromArray) + "|" + keysOf.join(",");
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SpreadAndRestCopyIntegerKeysFirst(bool tracked)
    {
        Assert.Equal("""{"0":7,"1":5,"3":9,"z":1,"y":2,"b":2}|{"0":7,"1":5,"z":1}|{"0":"p","1":"q"}|0,1,3,z,y,b""", Run(Order, tracked));
    }

    [Fact]
    public void SpreadResultStaysTrackedSoItEnumeratesAfterMutation()
    {
        Assert.Equal("""["0","1","z","y","b"]|["0","1","y","b","z"]|["a","c"]""", Run("""
            function main(): string {
                const a: any = { z: 1, 1: 5, y: 2, 0: 7 };
                const s: any = { ...a, b: 2 };
                const first = Object.keys(s);
                delete s.z; s.z = 3;
                const copy: any = { a: 1, ...{}, c: 2 };
                return JSON.stringify(first) + "|" + JSON.stringify(Object.keys(s)) + "|" + JSON.stringify(Object.keys(copy));
            }
            """, selectNatives: false));
    }

    [Fact]
    public void ClassInstanceAndStringSpread()
    {
        Assert.Equal("""{"0":"a","1":"b","2":"c"}|{"x":1,"y":2}""", Run("""
            class P { x: number = 1; y: number = 2; m(): number { return 1; } }
            function main(): string {
                const text: any = { ..."abc" };
                const inst: any = { ...new P() };
                return JSON.stringify(text) + "|" + JSON.stringify(inst);
            }
            """, selectNatives: true));
    }
}
