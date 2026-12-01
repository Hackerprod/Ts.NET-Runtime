using System.Buffers.Binary;
using System.Globalization;
using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.Syntax;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

public sealed class OrdinaryPlusTests
{
    private const byte ScopedPlus = 0xD8;

    [Fact]
    public void OneSiteAcceptsChangingPrimitivePairsAndProducesNumber()
    {
        var image = Compile("function sum(a: any, b: any): any { return a + b; }");
        var vm = new Vm();
        TsValue Run(TsValue a, TsValue b) => vm.Execute(image, "sum", [a, b])!;

        Assert.Equal("foobar", Assert.IsType<TsStringValue>(Run(TsValue.FromString("foo"), TsValue.FromString("bar"))).Value);
        Assert.Equal("x2", Assert.IsType<TsStringValue>(Run(TsValue.FromString("x"), TsValue.FromInt32(2))).Value);
        Assert.Equal("2x", Assert.IsType<TsStringValue>(Run(TsValue.FromInt32(2), TsValue.FromString("x"))).Value);
        Assert.Equal(3.75, Assert.IsType<TsFloat64Value>(Run(TsValue.FromFloat64(1.25), TsValue.FromFloat32(2.5f))).Value);
        Assert.Equal(5d, Assert.IsType<TsFloat64Value>(Run(TsValue.FromInt32(3), TsValue.FromInt32(2))).Value);
        double z = Assert.IsType<TsFloat64Value>(Run(TsValue.FromFloat64(-0d), TsValue.FromFloat32(-0f))).Value;
        Assert.Equal(double.NegativeInfinity, 1 / z);
        Assert.True(double.IsNaN(Assert.IsType<TsFloat64Value>(Run(TsValue.FromFloat64(double.PositiveInfinity), TsValue.FromFloat64(double.NegativeInfinity))).Value));
        Assert.Equal(double.PositiveInfinity, Assert.IsType<TsFloat64Value>(Run(TsValue.FromFloat64(double.MaxValue), TsValue.FromFloat64(double.MaxValue))).Value);
    }

    [Fact]
    public void MixedStaticLanesUseCanonicalTextAcrossCultures()
    {
        var image = Compile("""
            function anyLeft(a: any, b: number): any { return a + b; }
            function anyRight(a: float64, b: any): any { return a + b; }
            function textLeft(a: string, b: any): any { return a + b; }
            function textRight(a: any, b: string): any { return a + b; }
            function literal(a: any): any { return 2 + (a as any); }
            """);
        var vm = new Vm();
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            AssertText("anyLeft", "x1e-7", TsValue.FromString("x"), TsValue.FromFloat64(1e-7));
            AssertText("anyRight", "1e+21y", TsValue.FromFloat64(1e21), TsValue.FromString("y"));
            AssertText("textLeft", "x0", TsValue.FromString("x"), TsValue.FromFloat64(-0d));
            AssertText("textRight", "Infinityy", TsValue.FromFloat64(double.PositiveInfinity), TsValue.FromString("y"));
            AssertText("textRight", "5e-324y", TsValue.FromFloat64(double.Epsilon), TsValue.FromString("y"));
            AssertText("textRight", "0.10000000149011612y", TsValue.FromFloat32(0.1f), TsValue.FromString("y"));
            AssertText("literal", "2x", TsValue.FromString("x"));
        }
        finally { CultureInfo.CurrentCulture = previous; }
        void AssertText(string entry, string expected, params TsValue[] args) =>
            Assert.Equal(expected, Assert.IsType<TsStringValue>(vm.Execute(image, entry, args)).Value);
    }

    [Fact]
    public void PreservesLegacyLanesForUnadmittedActualCarriersAndStaticWidths()
    {
        var image = Compile("""
            function integers(a: any, b: any): any { return a + b; }
            function numbers(a: any, b: number): any { return a + b; }
            function text(a: any, b: string): any { return a + b; }
            function wide(a: any, b: int64): int64 { return a + b; }
            function unsigned(a: any, b: uint64): uint64 { return a + b; }
            function single(a: any, b: float32): float32 { return a + b; }
            function decimals(a: any, b: decimal): decimal { return a + b; }
            """);
        var vm = new Vm();
        var wide = TsValue.FromInt64(9_007_199_254_740_993);
        var two = TsValue.FromInt32(2);
        Assert.Equal(9_007_199_254_740_995, Assert.IsType<TsInt64Value>(vm.Execute(image, "integers", [wide, two])).Value);
        Assert.Equal(0.5d, Assert.IsType<TsFloat64Value>(vm.Execute(image, "numbers", [TsValue.Null, TsValue.FromFloat64(0.5)])).Value);
        Assert.Equal("9007199254740993y", Assert.IsType<TsStringValue>(vm.Execute(image, "text", [wide, TsValue.FromString("y")])).Value);
        Assert.Equal(9_007_199_254_740_995, Assert.IsType<TsInt64Value>(vm.Execute(image, "wide", [two, wide])).Value);
        foreach (string name in new[] { "wide", "unsigned", "single", "decimals" })
            Assert.DoesNotContain(ScopedPlus, Ops(image, name));
    }

    [Fact]
    public void OnlyRealPlusInTemplatesChangesAndUnaffectedFramesStayUnmarked()
    {
        const string plain = """
            function plain(n: any): string { return `x${n}y`; }
            function typed(a: number, b: number): number { return a + b; }
            """;
        var unaffected = Compile(plain);
        Assert.Equal(2, Version(unaffected));
        Assert.DoesNotContain(ScopedPlus, Ops(unaffected, "plain"));
        Assert.Contains(Opcodes.AddF64, Ops(unaffected, "typed"));

        var eligible = Compile(plain + """
            function nested(n: any): string { return `x${n + 2}y`; }
            """);
        Assert.Equal(17, Version(eligible));
        Assert.Single(Ops(eligible, "nested"), x => x == ScopedPlus);
        Assert.DoesNotContain(ScopedPlus, Ops(eligible, "plain"));
        Assert.Equal(unaffected.Functions[unaffected.FunctionIndex["typed"]].Instructions,
            eligible.Functions[eligible.FunctionIndex["typed"]].Instructions);
        var vm = new Vm();
        Assert.Equal("x1E-07y", Assert.IsType<TsStringValue>(vm.Execute(eligible, "plain", [TsValue.FromFloat64(1e-7)])).Value);
        Assert.Equal("xR2y", Assert.IsType<TsStringValue>(vm.Execute(eligible, "nested", [TsValue.FromString("R")])).Value);
    }

    [Fact]
    public void ValidBranchMergeAndOrdinaryDispatchLimits()
    {
        var image = Compile("""
            function branch(test: boolean, a: any, b: any): any {
                let result: any = "";
                if (test) { result = a + b; } else { result = b + a; }
                return result;
            }
            function scoped(a: any, b: any): any { return a + b; }
            function legacy(a: string, b: string): string { return a + b; }
            """);
        Assert.Equal(2, Ops(image, "branch").Count(x => x == ScopedPlus));
        var prefix = TsValue.FromString(new string('s', 32));
        var tail = TsValue.FromString("t");
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        var read = BytecodeSerializer.Deserialize(stream);
        var vm = new Vm();
        Assert.Equal("t" + new string('s', 32),
            Assert.IsType<TsStringValue>(vm.Execute(read, "branch", [TsValue.FromBool(false), prefix, tail])).Value);
        foreach (string name in new[] { "legacy", "scoped" })
        {
            var normal = new Vm(new VMRuntimeLimits { MaximumInstructions = 4, MaximumMemoryBytes = 128 });
            Assert.Equal(new string('s', 32) + "t",
                Assert.IsType<TsStringValue>(normal.Execute(read, name, [prefix, tail])).Value);
            var limited = new Vm(new VMRuntimeLimits { MaximumInstructions = 3, MaximumMemoryBytes = 128 });
            Assert.Contains("Execution limit exceeded",
                Assert.Throws<InvalidOperationException>(() => limited.Execute(read, name, [prefix, tail])).Message);
        }
    }

    [Fact]
    public void RightThrowAndGeneratorResumePreserveEvaluationOrder()
    {
        var image = Compile("""
            let trace = "";
            function left(): any { trace = trace + "L"; return "R"; }
            function right(fail: boolean): number {
                trace = trace + "R";
                if (fail) throw "right";
                return 2;
            }
            function direct(fail: boolean): string {
                try { return left() + right(fail); }
                catch (e) { return "caught:" + String(e); }
            }
            function* steps(value: any): any {
                const input: any = value + 2;
                yield input;
                yield 2 + value;
            }
            export function main(): string {
                const safe = direct(false);
                const abrupt = direct(true);
                const iterator = steps("R");
                const a = iterator.next().value;
                const b = iterator.next().value;
                return [safe, abrupt, trace, a, b].join("|");
            }
            """);
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        var read = BytecodeSerializer.Deserialize(stream);
        Assert.Single(Ops(read, "direct"), x => x == ScopedPlus);
        Assert.Equal(2, Ops(read, "steps").Count(x => x == ScopedPlus));
        Assert.Equal("R2|caught:right|LRLR|R2|2R",
            Assert.IsType<TsStringValue>(new Vm().Execute(read, "main")).Value);
    }

    [Fact]
    public void ExplicitInt64DirectReturnPreservesOnlyTheOldInt64Lane()
    {
        var unaffected = Compile("""
            function direct(a: any, b: any): int64 { return (a + b); }
            function pure(a: int64, b: int64): int64 { return a + b; }
            """);
        Assert.Equal(2, Version(unaffected));
        foreach (string name in new[] { "direct", "pure" })
        {
            Assert.Contains(Opcodes.AddI64, Ops(unaffected, name));
            Assert.DoesNotContain(ScopedPlus, Ops(unaffected, name));
        }
        var vm = new Vm();
        Assert.Equal(3L, Assert.IsType<TsInt64Value>(vm.Execute(unaffected, "direct",
            [TsValue.FromFloat64(1.25), TsValue.FromFloat64(2.5)])).Value);
        Assert.Equal(9_007_199_254_740_995L, Assert.IsType<TsInt64Value>(vm.Execute(unaffected, "pure",
            [TsValue.FromInt64(9_007_199_254_740_993L), TsValue.FromInt64(2)])).Value);

        var mixed = Compile("""
            function helper(a: any, b: any): any { return a + b; }
            function indirect(a: any, b: any): int64 { return helper(a, b); }
            function nested(a: any, b: any): int64 { return (a + b) + 3; }
            function floatLane(a: any, b: number): int64 { return a + b; }
            async function wrapped(a: any, b: any): Promise<int64> { return a + b; }
            """);
        Assert.Equal(17, Version(mixed));
        foreach (string name in new[] { "helper", "nested", "floatLane", "wrapped" })
            Assert.Single(Ops(mixed, name), op => op == ScopedPlus);
        Assert.Contains(Opcodes.AddI64, Ops(mixed, "nested"));
        Assert.DoesNotContain(Opcodes.AddI64, Ops(mixed, "wrapped"));
        Assert.Equal(3.75d, Assert.IsType<TsFloat64Value>(vm.Execute(mixed, "indirect",
            [TsValue.FromFloat64(1.25), TsValue.FromFloat64(2.5)])).Value);
        Assert.Equal("x2", Assert.IsType<TsStringValue>(vm.Execute(mixed, "indirect",
            [TsValue.FromString("x"), TsValue.FromInt32(2)])).Value);
        Assert.Equal(3.75d, Assert.IsType<TsFloat64Value>(vm.Execute(mixed, "floatLane",
            [TsValue.FromFloat64(1.25), TsValue.FromFloat64(2.5)])).Value);
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new Lexer(source).Tokenize());
        var syntax = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(syntax);
        Assert.Empty(binder.Diagnostics.All);
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }

    private static IEnumerable<byte> Ops(BytecodeModule image, string name)
    {
        var code = image.Functions[image.FunctionIndex[name]].Instructions;
        for (int ip = 0; ip < code.Length; ip += OpcodeFormats.InstructionSize(code[ip]))
            yield return code[ip];
    }

    private static int Version(BytecodeModule module)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, module);
        return BinaryPrimitives.ReadInt32LittleEndian(stream.ToArray().AsSpan(4));
    }
}
