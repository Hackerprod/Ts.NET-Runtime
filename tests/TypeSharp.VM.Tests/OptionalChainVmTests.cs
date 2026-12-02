using TypeSharp.Interop.Marshalling;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// RT-11: at the value level a short-circuited chain is undefined (TsValue.Void), a real null read through a chain
// stays TsValue.Null, and nothing after the first nullish `?.` runs.
public sealed class OptionalChainVmTests
{
    private const string Prelude = """
        class Inner { v: number = 5; z: number | null = null; }
        class Lob {
            id: number = 7; inner: Inner | null = null; real: Inner = new Inner(); members: number[] = [];
            get(k: number): number { return k + this.id; }
        }
        let calls: number = 0;
        function tick(): number { calls = calls + 1; return 0; }
        """;

    private static BytecodeModule Compile(string code)
    {
        var previous = ChainDepthVerifier.Enabled;
        ChainDepthVerifier.Enabled = true; // an unbalanced chain exit fails the compile, in Release too
        try
        {
            var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(Prelude + "\n" + code).Tokenize());
            var tree = parser.Parse();
            Assert.Empty(parser.Diagnostics);
            var binder = new TypeSharp.Semantics.Binder.Binder();
            var bound = binder.Bind(tree);
            Assert.DoesNotContain(binder.Diagnostics.All, d => d.Severity == TypeSharp.Syntax.Diagnostics.DiagnosticSeverity.Error);
            return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        }
        finally
        {
            ChainDepthVerifier.Enabled = previous;
        }
    }

    private static TsValue Run(string code, string entry = "main", params TsValue[] args) =>
        new Vm().Execute(Compile(code), entry, args.Length == 0 ? null : args);

    [Fact]
    public void ShortCircuitIsVoidAndRealNullStaysNull()
    {
        var module = Compile("""
            function viaIndex(l: Lob | null): any { return l?.members[tick()]; }
            function viaCall(l: Lob | null): any { return l?.get(tick()); }
            function viaDeep(l: Lob | null): any { return l?.real.v; }
            function realNull(l: Lob | null): any { return l?.inner; }
            function nullBehindChain(l: Lob | null): any { return l?.real.z; }
            function callCount(): string { return "" + calls; }
            """);
        var vm = new Vm();
        Assert.Same(TsValue.Void, vm.Execute(module, "viaIndex", [TsValue.Null]));
        Assert.Same(TsValue.Void, vm.Execute(module, "viaCall", [TsValue.Null]));
        Assert.Same(TsValue.Void, vm.Execute(module, "viaDeep", [TsValue.Null]));
        Assert.Equal("0", Assert.IsType<TsStringValue>(vm.Execute(module, "callCount")).Value);
    }

    [Fact]
    public void NullFieldAndShortCircuitDifferThroughTheSameChain()
    {
        var text = Assert.IsType<TsStringValue>(Run("""
            function show(v: any): string { return v === undefined ? "u" : v === null ? "n" : "" + v; }
            export function main(): string {
                const present: Lob | null = new Lob();
                const absent: Lob | null = null;
                return [show(present?.inner), show(present?.real.z), show(absent?.inner), show(absent?.real.z),
                    show(present?.real.v)].join(",");
            }
            """)).Value;
        Assert.Equal("n,n,u,u,5", text);
    }

    [Fact]
    public void ArgumentsAndIndexOperandsOfAShortCircuitedChainAreNotEvaluated()
    {
        var text = Assert.IsType<TsStringValue>(Run("""
            export function main(): string {
                const absent: Lob | null = null;
                const present: Lob | null = new Lob();
                absent?.get(tick());
                absent?.members[tick()];
                absent?.real.v + "x";
                const afterAbsent = calls;
                present?.get(tick());
                present?.members[tick()];
                return afterAbsent + "," + calls;
            }
            """)).Value;
        Assert.Equal("0,2", text);
    }

    [Fact]
    public void ParenthesisedChainThrowsATypeErrorOnUndefined()
    {
        var text = Assert.IsType<TsStringValue>(Run("""
            export function main(): string {
                const absent: Lob | null = null;
                let seen = "none";
                try { const x = (absent?.real).v; seen = "no throw"; } catch (e) { seen = (e as any).name; }
                return seen;
            }
            """)).Value;
        Assert.Equal("TypeError", text);
    }

    [Fact]
    public void ChainInsideLoopsAndCatchKeepsTheStackBalanced()
    {
        var text = Assert.IsType<TsStringValue>(Run("""
            export function main(): string {
                const list: (Lob | null)[] = [new Lob(), null, new Lob()];
                let total = 0;
                let nulls = 0;
                for (const l of list) {
                    try { total += l?.get(1) ?? 0; if (l?.real.v === undefined) nulls++; }
                    finally { total += l?.id ?? 100; }
                }
                return total + "," + nulls;
            }
            """)).Value;
        Assert.Equal("130,1", text);
    }
}
