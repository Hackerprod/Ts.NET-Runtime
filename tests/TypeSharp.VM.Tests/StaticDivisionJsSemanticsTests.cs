using TypeSharp.IR;
using TypeSharp.IR.Optimizations;
using TypeSharp.Syntax;
using TypeSharp.Syntax.Parser;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;
using Binder = TypeSharp.Semantics.Binder.Binder;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// RT-27/RT-28: `/` and `%` on statically integer operands follow JS `number` semantics (never truncate, never throw).
// Every case runs unoptimized and through IRPipeline; programs must bind without diagnostics.
public sealed class StaticDivisionJsSemanticsTests
{
    private static TsValue? Exec(string body, bool optimize, string ret = "any")
    {
        var tokens = new Lexer($"function main(): {ret} {{ {body} }}").Tokenize();
        var parser = new Parser(tokens);
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(parser.Diagnostics);
        Assert.Empty(binder.Diagnostics.All);
        var ir = new IRGenerator().Generate(bound);
        if (optimize) { var p = new IRPipeline(); foreach (var f in ir.Functions) p.Optimize(f); }
        var module = BytecodeCompiler.Compile(ir);
        BytecodeVerifier.Verify(module);
        return new Vm().Execute(module, "main", []);
    }

    private static void Both(string body, Action<TsValue?> check)
    {
        check(Exec(body, false));
        check(Exec(body, true));
    }

    private static void F(string body, double expected) => Both(body, v =>
        Assert.Equal(expected, Assert.IsType<TsFloat64Value>(v).Value));

    private static void I(string body, long expected) => Both(body, v =>
        Assert.Equal(expected, Assert.IsType<TsInt64Value>(v).Value));

    private static void NegZero(string body) => Both(body, v =>
    {
        var d = Assert.IsType<TsFloat64Value>(v).Value;
        Assert.Equal(0d, d);
        Assert.True(double.IsNegative(d));
    });

    [Theory]
    [InlineData("const k = 1781918434515; return k / 2;", 890959217257.5)]
    [InlineData("return [1,2,3].length / 2;", 1.5)]
    [InlineData("const s = 3000000000; return s / 7;", 428571428.5714286)]
    [InlineData("return 7 / 2;", 3.5)]
    [InlineData("const x: int32 = 7; return x / 2;", 3.5)]
    [InlineData("const x: int64 = 7i64; return x / 2i64;", 3.5)]
    [InlineData("return 2147483647 / 2;", 1073741823.5)]
    [InlineData("let c: int32 = 5; let d: number = c; d /= 2; return d;", 2.5)]
    [InlineData("let n = 7; n /= 2; return n;", 3.5)]
    [InlineData("return Math.floor(-7 / 2);", -4)]
    [InlineData("return Math.floor(7 / 2);", 3)]
    [InlineData("return Math.trunc(-7 / 2);", -3)]
    [InlineData("return Math.round(7 / 2);", 4)]
    [InlineData("return Math.ceil(7 / 2);", 4)]
    [InlineData("let s = 0; for (let i: int32 = 1; i < 5; i++) { s += i / 2; } return s;", 5)]
    [InlineData("const x: int32 = -2147483647 - 1; return x / -1;", 2147483648)]
    [InlineData("return 7 % 2.5;", 2)]
    [InlineData("return -5 % 3;", -2)]
    [InlineData("return 5 % -3;", 2)]
    public void FractionalAndFloatResults(string body, double expected) => F(body, expected);

    [Theory]
    [InlineData("return 6 / 3;", 2)]
    [InlineData("return 7 % 2;", 1)]
    [InlineData("const x: int32 = 7; return x % 4;", 3)]
    [InlineData("const a: int64 = 9007199254740993; return a / 1;", 9007199254740993)]
    [InlineData("const a: int64 = 9007199254740993; return a % 10;", 3)]
    [InlineData("let c: int32 = 7; c = (c % 4) | 0; return c;", 3)]
    public void ExactIntegerResultsKeepInt64Carrier(string body, long expected)
    {
        // Int64 carrier unless the source narrows it (the `| 0` row is Int32)
        Both(body, v => Assert.Equal(expected, v switch { TsInt64Value l => l.Value, TsInt32Value i => i.Value, _ => throw new Xunit.Sdk.XunitException(v?.ToString()) }));
    }

    [Theory]
    [InlineData("return 7 / 0;", double.PositiveInfinity)]
    [InlineData("return -7 / 0;", double.NegativeInfinity)]
    [InlineData("return 1 / -0;", double.NegativeInfinity)]
    [InlineData("const x: int32 = 5; return x / 0;", double.PositiveInfinity)]
    [InlineData("const x: int32 = -5; return x / 0;", double.NegativeInfinity)]
    [InlineData("return ({ v: 7 }).v / 0;", double.PositiveInfinity)]
    [InlineData("return 7 / 0 > 1000 ? 1 : 0;", 1)]
    public void ZeroDivisionIsIeee(string body, double expected) => Both(body, v =>
        Assert.Equal(expected, v switch { TsFloat64Value d => d.Value, TsInt32Value i => i.Value, TsInt64Value l => l.Value, _ => double.NaN }));

    [Theory]
    [InlineData("return 0 / 0;")]
    [InlineData("return 7 % 0;")]
    [InlineData("const x: int32 = 5; return x % 0;")]
    [InlineData("const x: int64 = 0i64; return x / 0i64;")]
    [InlineData("let c = 5; c %= 0; return c;")]
    public void ZeroZeroAndModuloByZeroAreNaN(string body) => Both(body, v =>
        Assert.True(double.IsNaN(Assert.IsType<TsFloat64Value>(v).Value)));

    [Theory]
    [InlineData("return -4 % 2;")]
    [InlineData("const z = -4; return z % 2;")]
    [InlineData("return 0 / -5;")]
    [InlineData("return -1 % 1;")]
    [InlineData("const m: int32 = -2147483647 - 1; return m % -1;")]
    public void NegativeZeroResultsKeepTheSign(string body) => NegZero(body);

    [Fact]
    public void NegativeZeroPrintsAsZeroButKeepsItsSign()
    {
        Both("return `${-4 % 2}`;", v => Assert.Equal("0", Assert.IsType<TsStringValue>(v).Value));
        Both("const x: int32 = -4; return \"a\" + (x % 2);", v => Assert.Equal("a0", Assert.IsType<TsStringValue>(v).Value));
        Both("const x: int32 = -4; return String(x % 2);", v => Assert.Equal("0", Assert.IsType<TsStringValue>(v).Value));
        Both("const x: int32 = -4; return JSON.stringify(x % 2);", v => Assert.Equal("0", Assert.IsType<TsStringValue>(v).Value));
        Both("const x: any = -0; return `${x}`;", v => Assert.Equal("0", Assert.IsType<TsStringValue>(v).Value));
        Both("const x: int32 = -4; const o: any = { \"0\": 5 }; return o[x % 2];", v => Assert.Equal(5, Assert.IsType<TsInt32Value>(v).Value));
        Both("const x: int32 = -4; return 1 / (x % 2);", v => Assert.Equal(double.NegativeInfinity, Assert.IsType<TsFloat64Value>(v).Value));
    }

    [Fact]
    public void BitwiseAndCastIdiomsTruncateAndStayInt32()
    {
        Both("const a: int32 = 7; const c: int32 = (a / 2) | 0; return c;", v => Assert.Equal(3, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: int32 = -7; const c: int32 = (a / 2) >> 0; return c;", v => Assert.Equal(-3, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: int32 = 7; const c: int32 = ~~(a / 2); return c;", v => Assert.Equal(3, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: int32 = 7; const c: int32 = (a / 2) as int32; return c;", v => Assert.Equal(3, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: int32 = -7; const c: int32 = (a / 2) as int32; return c;", v => Assert.Equal(-3, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: int32 = 7; const c: int64 = (a / 2) as int64; return c;", v => Assert.Equal(3L, Assert.IsType<TsInt64Value>(v).Value));
        Both("const z: number = 3e10; return z as int64;", v => Assert.Equal(30000000000L, Assert.IsType<TsInt64Value>(v).Value));
        Both("const a: int64 = 7i64; const c: int64 = (a / 2) | 0; return c;", v => Assert.Equal(3, Assert.IsType<TsInt32Value>(v).Value));
        Both("return (7 / 0) | 0;", v => Assert.Equal(0, Assert.IsType<TsInt32Value>(v).Value));
        Both("const z: number = 3e10; return z | 0;", v => Assert.Equal(-64771072, Assert.IsType<TsInt32Value>(v).Value));
        Both("const z: number = 2147483648; return z | 0;", v => Assert.Equal(int.MinValue, Assert.IsType<TsInt32Value>(v).Value));
        Both("const z: number = 0 / 0; return z | 0;", v => Assert.Equal(0, Assert.IsType<TsInt32Value>(v).Value));
    }

    // Review B2 N1: bitwise results are typed `number` (JS): following arithmetic must NOT wrap at 32 bits.
    [Theory]
    [InlineData("const x: number = 2000000000; return (x | 0) + (x | 0);", 4000000000d)]
    [InlineData("const x: number = 100000; return (x | 0) * (x | 0);", 10000000000d)]
    [InlineData("const h: number = 2147483647; return (h | 0) + 1;", 2147483648d)]
    [InlineData("const x: number = 100000; return (x & 16777215) * (x & 16777215);", 10000000000d)]
    [InlineData("const x: number = 2000000000; const y = x | 0; return y + y;", 4000000000d)]
    [InlineData("const x: number = 2000000000; const y = x | 0; return y * 3;", 6000000000d)]
    [InlineData("const x: number = 2000000000; let t = 0; const y = x | 0; t += y; t += y; return t;", 4000000000d)]
    public void BitwiseResultsStayNumberTypedSoArithmeticDoesNotWrap(string body, double expected) => Both(body, v =>
        Assert.Equal(expected, v switch { TsFloat64Value d => d.Value, TsInt32Value i => i.Value, TsInt64Value l => (double)l.Value, _ => double.NaN }));

    [Fact]
    public void BitwiseAndCastResultsAreAssignableToIntegerTargets()
    {
        Both("const x: number = 7.9; let r: int32 = x | 0; return r;", v => Assert.Equal(7, Assert.IsType<TsInt32Value>(v).Value));
        Both("function f(k: int32): int32 { return k + 1; } const k: number = 41.5; return f(k | 0);", v => Assert.Equal(42, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: int32 = 7; const b: int32 = 2; return (a / b) | 0;", v => Assert.Equal(3, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: number = 9; const c: int64 = (a / 2) >> 0; return c;", v => Assert.Equal(4, Assert.IsType<TsInt32Value>(v).Value));
        Both("const a: number = 9; const c: int32 = ~~a; return c;", v => Assert.Equal(9, Assert.IsType<TsInt32Value>(v).Value));
        Exec("function g(a: int32, b: int32): int32 { return (a / b) | 0; } return g(7, 2);", false);
    }

    // Review B2 N2: ToInt32 wraps only in bitwise ops; element access keeps JS "no such index".
    [Fact]
    public void FloatIndexBeyondInt32IsUndefinedAndNeverAliasesLowIndexes()
    {
        Both("const a = [10, 20, 30]; const i: number = 4294967296.5; return a[i] === undefined;", v => Assert.True(Assert.IsType<TsBoolValue>(v).Value));
        Both("const a = [10, 20, 30]; const i: number = 4294967297.5; return a[i] === undefined;", v => Assert.True(Assert.IsType<TsBoolValue>(v).Value));
        Both("const a = [10, 20, 30]; const i: any = 4294967296.5; return a[i] === undefined;", v => Assert.True(Assert.IsType<TsBoolValue>(v).Value));
        // the store keeps its pre-existing out-of-range failure and never touches a[0]
        Assert.ThrowsAny<Exception>(() => Exec("const a = [10, 20, 30]; const i: number = 4294967296.5; a[i] = 99; return a[0];", false));
    }

    [Fact]
    public void OutOfRangeAndNonFiniteIndexesSaturateIdenticallyOnEveryRuntime()
    {
        foreach (var literal in new[] { "1e300", "-1e300", "2147483648", "-2147483649", "4294967296.5" })
        {
            Both($"const a = [10, 20, 30]; const i: any = {literal}; return a[i] === undefined;", v => Assert.True(Assert.IsType<TsBoolValue>(v).Value));
            Both($"const a = [10, 20, 30]; const i: number = {literal}; return a[i] === undefined;", v => Assert.True(Assert.IsType<TsBoolValue>(v).Value));
            if (literal is "4294967296.5")
                Assert.ThrowsAny<Exception>(() => Exec($"const a = [10, 20, 30]; const i: number = {literal}; a[i] = 99; return a[0];", false));
        }
    }

    [Fact]
    public void Float32DivisionAndModuloAreIeee()
    {
        var module = Compile("function main(a: float32, b: float32): any { return [a / b, a % b]; }");
        var arr = Assert.IsType<TsArrayValue>(new Vm().Execute(module, "main", [TsValue.FromFloat32(5f), TsValue.FromFloat32(0f)]));
        Assert.Equal(float.PositiveInfinity, ((TsFloat32Value)arr.Value.Get(0)).Value);
        Assert.True(double.IsNaN(((TsFloat64Value)arr.Value.Get(1)).Value));
    }

    [Fact]
    public void BigintAndDecimalKeepTheirOwnRules()
    {
        Both("return 4n / 2n;", v => Assert.Equal(2, ((TsBigIntValue)v!).Value));
        Both("return 7n / 2n;", v => Assert.Equal(3, ((TsBigIntValue)v!).Value));
        Assert.ThrowsAny<Exception>(() => Exec("return 1n / 0n;", false));
    }

    [Fact]
    public void ModuleUsingStaticIntDivisionIsWrittenAsVersion19()
    {
        var module = Compile("function main(a: int32, b: int32): any { return a / b; }");
        var ms = new MemoryStream();
        BytecodeSerializer.Serialize(ms, module);
        Assert.Equal(19, BitConverter.ToInt32(ms.ToArray(), 4));
        var loaded = BytecodeSerializer.Deserialize(new MemoryStream(ms.ToArray()));
        Assert.Equal(1.5, Assert.IsType<TsFloat64Value>(new Vm().Execute(loaded, "main", [TsValue.FromInt32(3), TsValue.FromInt32(2)])).Value);
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new Parser(new Lexer(source).Tokenize());
        var binder = new Binder();
        var bound = binder.Bind(parser.Parse());
        Assert.Empty(binder.Diagnostics.All);
        return BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
    }
}
