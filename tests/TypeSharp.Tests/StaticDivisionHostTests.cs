using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Interop.HostExports;
using Xunit;

namespace TypeSharp.Tests;

// RT-27/RT-28 at Hosting level (real compile diagnostics + Marshaller), not the VM Run() helpers.
public sealed class TakeHost
{
    [TsExport("takeUInt")] public uint TakeUInt(uint v) => v;
    [TsExport("takeByte")] public byte TakeByte(byte v) => v;
    [TsExport("takeInt")] public int TakeInt(int v) => v;
    [TsExport("takeShort")] public short TakeShort(short v) => v;
}

public sealed class StaticDivisionHostTests
{
    private static async Task<TypeSharpRuntime> Build(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "typesharp_static_div_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "main.ts");
        await File.WriteAllTextAsync(file, source);
        return await new TypeSharpRuntimeBuilder().AddSourceFile(file).BuildAsync();
    }

    private static async Task<TypeSharpRuntime> BuildWithHost(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "typesharp_static_div_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "app.ts"), source);
        var b = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir);
        b.AddHostService("h", new TakeHost());
        return await b.BuildAsync();
    }

    // Review B2 N3: previously defined conversions are untouched; only the old silent 0 cases change; failures are catchable.
    [Fact]
    public async Task PreexistingHostArgumentConversionsAreUnchanged()
    {
        await using var r = await BuildWithHost("""
            export function a(): any { const k: int32 = 0 - 1; return takeUInt(k); }
            export function b(): any { const k: int32 = 300; return takeByte(k); }
            export function c(): any { const n: int32 = 21; return takeInt((n / 7) | 0); }
            export function d(): any { const n: int32 = 22; return takeShort((n % 7) | 0); }
            """);
        Assert.Equal(4294967295u, await r.InvokeAsync<uint>("app", "a"));
        Assert.Equal((byte)44, await r.InvokeAsync<byte>("app", "b"));
        Assert.Equal(3, await r.InvokeAsync<int>("app", "c"));
        Assert.Equal((short)1, await r.InvokeAsync<short>("app", "d"));
    }

    [Fact]
    public async Task UnrepresentableHostArgumentIsACatchableScriptRangeError()
    {
        await using var r = await BuildWithHost("""
            export function f(): string {
              const big: any = 3000000000 / 1;
              try { takeInt(big); return "no"; } catch (e) { return "caught"; }
            }
            export function g(): string {
              const z: any = 7 / 0;
              try { takeShort(z); return "no"; } catch (e) { return "caught"; }
            }
            export function h(): number { const half: any = 7 / 2; return takeInt(half); }
            """);
        Assert.Equal("caught", await r.InvokeAsync<string>("app", "f"));
        Assert.Equal("caught", await r.InvokeAsync<string>("app", "g"));
        Assert.Equal(3, await r.InvokeAsync<int>("app", "h"));
    }

    // Review B3: host narrowing depends on the carrier (Int32 keeps the legacy wrap, Int64/Float64 are range-checked).
    [Fact]
    public async Task HostNarrowingDependsOnTheNumericCarrier()
    {
        await using var r = await BuildWithHost("""
            export function lit300(): any { return takeByte(300); }
            export function div600(): string { try { takeByte(600 / 2); return "no"; } catch (e) { return "caught"; } }
            export function sub(): any { return takeUInt(0 - 1); }
            export function neg(): string { try { takeUInt(-1); return "no"; } catch (e) { return "caught"; } }
            export function wrap64(): any { return takeUInt(4294967296 / 1); }
            """);
        Assert.Equal((byte)44, await r.InvokeAsync<byte>("app", "lit300"));
        Assert.Equal("caught", await r.InvokeAsync<string>("app", "div600"));
        Assert.Equal(4294967295u, await r.InvokeAsync<uint>("app", "sub"));
        Assert.Equal("caught", await r.InvokeAsync<string>("app", "neg"));
        Assert.Equal(0u, await r.InvokeAsync<uint>("app", "wrap64"));
    }

    [Theory]
    [InlineData("export function main(): number { return 21 / 7; }", 3)]
    [InlineData("export function main(): number { const n: int32 = 21; return n % 4; }", 1)]
    [InlineData("export function main(): number { return 6 / 3; }", 2)]
    [InlineData("export function main(): int32 { return (7 / 2) | 0; }", 3)]
    [InlineData("export function main(): int32 { const a: int32 = 7; const c: int32 = (a / 2) >> 0; return c; }", 3)]
    [InlineData("export function main(): int32 { const a: int32 = 7; const c: int32 = ~~(a / 2); return c; }", 3)]
    [InlineData("export function main(): int32 { const a: int32 = 9; return (a / 2) as int32; }", 4)]
    [InlineData("export function main(): int32 { let c: int32 = 5; c = (c / 2) | 0; return c; }", 2)]
    [InlineData("function g(x: int32): int32 { return x; } export function main(): int32 { const a: int32 = 7; return g((a % 4) | 0); }", 3)]
    public async Task MarshalsIntegralResultsToInt(string source, int expected)
    {
        await using var runtime = await Build(source);
        Assert.Equal(expected, await runtime.InvokeAsync<int>("main", "main"));
    }

    [Fact]
    public async Task MarshalsIntoEveryIntegralHostType()
    {
        await using var runtime = await Build("export function main(): number { return 42 / 2; }");
        Assert.Equal(21L, await runtime.InvokeAsync<long>("main", "main"));
        Assert.Equal(21u, await runtime.InvokeAsync<uint>("main", "main"));
        Assert.Equal((short)21, await runtime.InvokeAsync<short>("main", "main"));
        Assert.Equal((ushort)21, await runtime.InvokeAsync<ushort>("main", "main"));
        Assert.Equal((byte)21, await runtime.InvokeAsync<byte>("main", "main"));
        Assert.Equal((sbyte)21, await runtime.InvokeAsync<sbyte>("main", "main"));
        Assert.Equal(21d, await runtime.InvokeAsync<double>("main", "main"));
    }

    [Fact]
    public async Task FractionalAndNonFiniteResultsToIntegralTypes()
    {
        await using var half = await Build("export function main(): number { return 7 / 2; }");
        Assert.Equal(3.5, await half.InvokeAsync<double>("main", "main"));
        Assert.Equal(3, await half.InvokeAsync<int>("main", "main")); // truncates toward zero
        await using var inf = await Build("export function main(): number { return 7 / 0; }");
        Assert.Equal(double.PositiveInfinity, await inf.InvokeAsync<double>("main", "main"));
        await Assert.ThrowsAsync<OverflowException>(() => inf.InvokeAsync<int>("main", "main"));
        await using var big = await Build("export function main(): number { return 3000000000 / 1; }");
        await Assert.ThrowsAsync<OverflowException>(() => big.InvokeAsync<int>("main", "main"));
        await Assert.ThrowsAsync<OverflowException>(() => big.InvokeAsync<short>("main", "main"));
        Assert.Equal(3000000000u, await big.InvokeAsync<uint>("main", "main"));
        await using var neg = await Build("export function main(): number { return -4 % 2; }");
        Assert.Equal(0, await neg.InvokeAsync<int>("main", "main"));
        Assert.True(double.IsNegative(await neg.InvokeAsync<double>("main", "main")));
        await using var nan = await Build("export function main(): number { return 0 / 0; }");
        Assert.True(double.IsNaN(await nan.InvokeAsync<double>("main", "main")));
    }

    [Theory]
    [InlineData("export function main(): number { const a: int32 = 7; const b: int32 = 2; const c: int32 = a / b; return c; }")]
    [InlineData("export function main(): number { let c: int32 = 5; c /= 2; return c; }")]
    [InlineData("export function main(): number { let c: int32 = 5; c %= 2; return c; }")]
    [InlineData("export function g(a: int32, b: int32): int32 { return a / b; }")]
    [InlineData("function f(x: int32): int32 { return x; } export function main(): number { const a: int32 = 7; return f(a % 3); }")]
    [InlineData("export function main(): number { const a = [1, 2, 3]; const mid: int32 = a.length / 2; return mid; }")]
    [InlineData("export function main(): number { const a: int64 = 7i64; const b: int64 = 2i64; const c: int64 = a / b; return 0; }")]
    [InlineData("export function main(): number { const a: int32 = 7; const c: int32 = Math.floor(a / 2); return c; }")]
    public async Task AssigningDivisionResultToIntegerTypeIsADiagnosticWithAHint(string source)
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => Build(source));
        // Math.floor/trunc results are number too (already an error before RT-27); only a direct `/` `%` gets the hint.
        Assert.Contains(source.Contains("Math.") ? "annot assign" : "produce a JS number", ex.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("export function main(): number { const a: int32 = 7; const b: number = a / 2; return b; }", 3.5)]
    [InlineData("export function main(): number { const a: int32 = 7; let c: number = a; c /= 2; return c; }", 3.5)]
    [InlineData("export function main(): number { const a = [1, 2, 3]; const mid: number = a.length / 2; return mid; }", 1.5)]
    [InlineData("export function main(): number { const a: int32 = 7; const c: int64 = (a / 2) as int64; return c; }", 3)]
    [InlineData("export function main(): number { const a: int32 = 7; const c: int64 = (a / 2) | 0; return c; }", 3)]
    [InlineData("export function main(): number { const a: int32 = -9; return Math.trunc(a / 2); }", -4)]
    [InlineData("export function main(): number { const a: int32 = -9; return Math.floor(a / 2); }", -5)]
    public async Task NumberTypedTargetsAndTruncationIdiomsCompile(string source, double expected)
    {
        await using var runtime = await Build(source);
        Assert.Equal(expected, await runtime.InvokeAsync<double>("main", "main"));
    }

    [Fact]
    public async Task NegativeZeroPrintsAsZeroInEveryStringPath()
    {
        await using var runtime = await Build("""
            export function main(): string {
              const x: int32 = -4;
              const o: any = { "0": "hit" };
              return `${x % 2}|` + (x % 2) + "|" + String(x % 2) + "|" + JSON.stringify(x % 2) + "|" + o[x % 2] + "|" + [x % 2].join(",") + "|" + (1 / (x % 2));
            }
            """);
        Assert.Equal("0|0|0|0|hit|0|-Infinity", await runtime.InvokeAsync<string>("main", "main"));
    }
}
