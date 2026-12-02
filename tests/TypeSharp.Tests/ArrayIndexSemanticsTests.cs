using Xunit;

namespace TypeSharp.Tests;

// RT-45: `a[key]` follows the JS array-index rule. Only integral, finite keys in range (or their
// canonical decimal string) address an element; other keys read undefined (string keys fall back to
// member lookup, so `a['length']` is 3) and writing them throws a catchable TypeError.
public sealed class ArrayIndexSemanticsTests
{
    private static Task<string> Run(string source) =>
        Rt08Harness.Run<string>("function J(a: any[]): string { return a.join(\",\"); }\n" + source);

    [Theory]
    [InlineData("NaN")]
    [InlineData("1.5")]
    [InlineData("-1")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    [InlineData("3")]
    [InlineData("4294967296")]
    [InlineData("4294967295")]
    [InlineData("2147483648")]
    [InlineData("true")]
    [InlineData("null")]
    [InlineData("undefined")]
    [InlineData("'x'")]
    [InlineData("'01'")]
    [InlineData("' 1'")]
    [InlineData("'1.5'")]
    [InlineData("'-1'")]
    [InlineData("''")]
    [InlineData("{}")]
    public async Task NonIndexKeysReadUndefinedOnAnyAndTypedArrays(string key)
    {
        Assert.Equal("true,true,true", await Run($$"""
            export function main(): string {
                const a: any = [10, 20, 30];
                const b: number[] = [10, 20, 30];
                const c: int32[] = [10, 20, 30];
                const k: any = {{key}};
                return J([a[k] === undefined, b[k] === undefined, c[k] === undefined]);
            }
            """));
    }

    [Fact]
    public async Task LiteralReceiverAndDirectKeys()
    {
        Assert.Equal("true,true,true", await Run("""
            export function main(): string {
                return J([[10, 20, 30][1.5] === undefined, [10, 20, 30][NaN] === undefined, [10, 20, 30][-1] === undefined]);
            }
            """));
    }

    [Fact]
    public async Task ValidIndexKeys()
    {
        Assert.Equal("10,20,10,30,20,20", await Run("""
            export function main(): string {
                const a: any = [10, 20, 30];
                const z: any = -0;
                const f: any = 1.0;
                return J([a[0], a[1], a[z], a[2], a["1"], a[f]]);
            }
            """));
    }

    [Fact]
    public async Task StringKeysUseMemberLookup()
    {
        Assert.Equal("3,3,20,true", await Run("""
            export function main(): string {
                const a: any = [10, 20, 30];
                const b: any = [10, 20, 30];
                return J([a["length"], b["length"], b["1"], a["nope"] === undefined]);
            }
            """));
    }

    [Fact]
    public async Task NonIndexWritesThrowTypeErrorAndLeaveElementsAlone()
    {
        Assert.Equal("TypeError,TypeError,TypeError,TypeError,TypeError,TypeError|10,20,30", await Run("""
            function t(a: any, k: any): string {
                try { a[k] = 99; return "no throw"; } catch (e: any) { return e.name; }
            }
            export function main(): string {
                const a: any = [10, 20, 30];
                const r = [t(a, NaN), t(a, 1.5), t(a, -1), t(a, "length"), t(a, "x"), t(a, 4294967296)];
                return J(r) + "|" + J([a[0], a[1], a[2]]);
            }
            """));
    }

    [Fact]
    public async Task TypedArrayWritesToNonIndexAlsoThrow()
    {
        Assert.Equal("TypeError|10", await Run("""
            export function main(): string {
                const a: number[] = [10, 20];
                let r = "no throw";
                try { a[NaN] = 99; } catch (e: any) { r = e.name; }
                return r + "|" + a[0];
            }
            """));
    }

    [Fact]
    public async Task IndexWritesStillWork()
    {
        Assert.Equal("6,true,7,7,99", await Run("""
            export function main(): string {
                const a: any = [10, 20, 30];
                a[5] = 99;
                a["2"] = 7;
                const f: any = 1.0;
                a[f] = 7;
                return J([a.length, a[4] === undefined, a[2], a[1], a[5]]);
            }
            """));
    }

    [Fact]
    public async Task HugeIndexWriteThrowsRangeErrorWithoutAllocating()
    {
        Assert.Equal("RangeError|3", await Run("""
            export function main(): string {
                const a: any = [10, 20, 30];
                let r = "no throw";
                try { a[100000000] = 1; } catch (e: any) { r = e.name; }
                return r + "|" + a.length;
            }
            """));
    }

    [Fact]
    public async Task StringsAndUint8ArrayKeepTheirBehaviour()
    {
        Assert.Equal("true,true,true,b,true,true", await Run("""
            export function main(): string {
                const s: any = "abc";
                const u: any = new Uint8Array([1, 2, 3]);
                return J([s[1.5] === undefined, s[NaN] === undefined, s[-1] === undefined, s["1"], u[NaN] === undefined, u[1.5] === undefined]);
            }
            """));
    }

    [Fact]
    public async Task NegativeZeroAndFloatIntegralWrites()
    {
        Assert.Equal("5,6", await Run("""
            export function main(): string {
                const a: any = [1, 2];
                const nz: any = -0;
                a[nz] = 5;
                const two: any = 2.0;
                a[two] = 6;
                return J([a[0], a[2]]);
            }
            """));
    }
}
