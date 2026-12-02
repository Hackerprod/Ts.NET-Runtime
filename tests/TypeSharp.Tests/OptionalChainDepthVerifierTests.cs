using TypeSharp.IR;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.VM.Bytecode;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Lexer = TypeSharp.Syntax.Lexer;
using Parser = TypeSharp.Syntax.Parser.Parser;

namespace TypeSharp.Tests;

// RT-11: every guard of an optional chain jumps to one shared exit block, so each guard and the normal path must
// reach it at the same operand stack depth. The depth check runs when a chain function is compiled to bytecode.
[Collection("ChainDepthVerifier")]
public sealed class OptionalChainDepthVerifierTests
{
    private const string Prelude = """
        class Inner { v: number = 5; self(): Inner { return this; } }
        class Lob {
            id: number = 7; inner: Inner | null = null; real: Inner = new Inner(); members: number[] = [];
            s: string = "ab"; d: Date | null = null; mp: Map<string, number> | null = null; st: Set<number> | null = null;
            fn: (() => number) | null = null;
            get(k: number): number { return k + this.id; }
            me(): Lob { return this; }
        }
        function tick(): number { return 0; }
        """;

    private static ModuleIR Generate(string source)
    {
        var parser = new Parser(new Lexer(Prelude + "\n" + source).Tokenize());
        var tree = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(tree);
        Assert.Empty(binder.Diagnostics.All.Where(d => d.Severity == TypeSharp.Syntax.Diagnostics.DiagnosticSeverity.Error));
        return new IRGenerator().Generate(bound);
    }

    private sealed class Enabled : IDisposable
    {
        private readonly bool _previous = ChainDepthVerifier.Enabled;
        public Enabled(bool value) => ChainDepthVerifier.Enabled = value;
        public void Dispose() => ChainDepthVerifier.Enabled = _previous;
    }

    public static IEnumerable<object[]> Shapes() =>
    [
        ["member", "l?.real.v"],
        ["member-call", "l?.get(tick())"],
        ["deep-call", "l?.me().me().real.self().v"],
        ["index", "l?.members[tick()]"],
        ["index-call", "l?.members.map((x: number) => x + 1)"],
        ["non-null", "l?.real!.v"],
        ["delete", "delete (l as any)?.real.v"],
        ["string", "l?.s.toUpperCase().length"],
        ["map", "l?.mp?.get(\"a\" + tick())"],
        ["set", "l?.st?.has(tick())"],
        ["date", "l?.d?.getTime()"],
        ["optional-callee", "l?.fn?.()"],
        ["nested-arguments", "l?.get(l?.members[tick()] ?? 0)"],
        ["in-binary", "(l?.id ?? 0) + (l?.get(tick()) ?? 1)"],
        ["parenthesised-end", "(l?.real).v"],
    ];

    [Theory]
    [MemberData(nameof(Shapes))]
    public void EveryChainFunctionIsStackConsistentAndChecked(string name, string expression)
    {
        using var _ = new Enabled(true);
        var module = Generate($$"""
            export function main(l: Lob | null): any { return {{expression}}; }
            """);
        var function = Assert.Single(module.Functions, f => f.Name == "main");
        Assert.True(function.HasOptionalChain, name);
        var compiled = BytecodeCompiler.Compile(module); // throws on an inconsistent join
        var main = compiled.Functions.Single(f => f.Name == "main");
        Assert.True(BytecodeVerifier.TryVerifyStackJoins(main), $"{name}: the stack check could not cover this function");
    }

    [Fact]
    public void AnInconsistentJoinIsRejected()
    {
        var function = new FunctionIR("bad", TsType.Void, [])
        {
            HasOptionalChain = true
        };
        var entry = function.CreateBlock();
        var other = function.CreateBlock();
        var join = function.CreateBlock();
        entry.Instructions.Add(new Instruction(Opcode.LoadConst_I32, 1));
        entry.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, 1));
        entry.Instructions.Add(new Instruction(Opcode.BranchTrue, other.Id));
        entry.Instructions.Add(new Instruction(Opcode.Branch, join.Id));
        other.Instructions.Add(new Instruction(Opcode.LoadConst_Void)); // one value too many on this path
        other.Instructions.Add(new Instruction(Opcode.Branch, join.Id));
        join.Instructions.Add(new Instruction(Opcode.Return));
        var module = new ModuleIR("bad");
        module.AddFunction(function);

        using (new Enabled(true))
        {
            var failure = Assert.Throws<BytecodeVerificationException>(() => BytecodeCompiler.Compile(module));
            Assert.Contains("incompatible stack join", failure.Message);
        }
        using (new Enabled(false))
            BytecodeCompiler.Compile(module); // switched off: the compiler does not look
    }

    [Fact]
    public void AConsistentJoinIsAccepted()
    {
        var function = new FunctionIR("good", TsType.Void, []) { HasOptionalChain = true };
        var entry = function.CreateBlock();
        var other = function.CreateBlock();
        var join = function.CreateBlock();
        entry.Instructions.Add(new Instruction(Opcode.LoadConst_Bool, 1));
        entry.Instructions.Add(new Instruction(Opcode.BranchTrue, other.Id));
        entry.Instructions.Add(new Instruction(Opcode.LoadConst_I32, 1));
        entry.Instructions.Add(new Instruction(Opcode.Branch, join.Id));
        other.Instructions.Add(new Instruction(Opcode.LoadConst_Void));
        other.Instructions.Add(new Instruction(Opcode.Branch, join.Id));
        join.Instructions.Add(new Instruction(Opcode.Return));
        var module = new ModuleIR("good");
        module.AddFunction(function);
        using var _ = new Enabled(true);
        BytecodeCompiler.Compile(module);
    }

    // The guard is generated before any argument, index operand or later link: nothing of the chain after the
    // first `?.` can run before the null test.
    [Theory]
    [InlineData("l?.get(tick())")]
    [InlineData("l?.members[tick()]")]
    [InlineData("l?.s.indexOf(\"a\", tick())")]
    [InlineData("l?.mp?.get(\"a\" + tick())")]
    [InlineData("l?.st?.has(tick())")]
    [InlineData("l?.d?.setTime(tick())")]
    public void GuardIsEmittedBeforeAnyArgumentIsEvaluated(string expression)
    {
        var module = Generate($$"""
            export function main(l: Lob | null): any { return {{expression}}; }
            """);
        var main = module.Functions.Single(f => f.Name == "main");
        var linear = main.Blocks.SelectMany(b => b.Instructions.Select(i => (Block: b.Id, Instruction: i))).ToList();
        int guard = linear.FindIndex(x => x.Instruction.Opcode == Opcode.NullCheck);
        Assert.True(guard >= 0, "no null guard");
        int tick = linear.FindIndex(x => x.Instruction.OperandObject as string == "tick");
        Assert.True(tick > guard, $"tick() at {tick} is not after the guard at {guard}");
        // one shared exit: a block that only yields undefined and joins the normal path
        Assert.Contains(main.Blocks, b => b.Instructions.Count == 2 && b.Instructions[0].Opcode == Opcode.LoadConst_Void &&
            b.Instructions[1].Opcode == Opcode.Branch);
    }

    [Fact]
    public void GoldenIrOfAMemberCallChain()
    {
        var module = Generate("""
            export function main(l: Lob | null): any { return l?.get(tick()); }
            """);
        var main = module.Functions.Single(f => f.Name == "main");
        string shape = string.Join(" | ", main.Blocks.Select(b => $"{b.Id}:" + string.Join(",", b.Instructions.Select(i => i.Opcode))));
        // 0: head -> temp, test; 1: shared exit (undefined); 2: null stub (pop the tested value, jump to 1);
        // 3: the receiver is read back from the temp, then tick() and the call, then the end block (4).
        Assert.Equal("0:LoadArg,StoreLocal,LoadLocal,NullCheck,BranchTrue,Branch | 1:LoadConst_Void,Branch | " +
            "2:Pop,Branch | 3:Pop,LoadLocal,Call,Call,Branch | 4:Return", shape);
    }
}
