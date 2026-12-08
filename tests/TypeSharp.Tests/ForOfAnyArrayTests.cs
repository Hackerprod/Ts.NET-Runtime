using Xunit;

namespace TypeSharp.Tests;

// RT-75 (the `any[]` clause): `for...of` over an array whose element type is `any` is an ordinary array iteration,
// not an unresolved element type. The source is lowered to the same snapshot as `T[]` (docs/lazy-for-of.md). A string
// literal and a tuple stay compile errors (the remaining RT-75 clauses).
public sealed class ForOfAnyArrayTests
{
    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    [Fact]
    public async Task AnyArray_ValuesOfDifferentKinds_MatchNode()
    {
        // node: 1,b,4294967296
        Assert.Equal("1,b,4294967296", await Run("""
            export function main(): string {
              const a: any[] = [1, "b", 4294967296];
              const out: string[] = [];
              for (const v of a) out.push(String(v));
              return out.join(",");
            }
            """));
    }

    [Fact]
    public async Task AnyArray_SumOfNumbers_PastInt32()
    {
        // node: 4294967299
        Assert.Equal("4294967299", await Run("""
            export function main(): string {
              const a: any[] = [4294967296, 2, 1];
              let total = 0;
              for (const v of a) total += v;
              return String(total);
            }
            """));
    }

    [Fact]
    public async Task AnyArray_Parameter_ArrayOfAny_ReadonlyAndRest()
    {
        // node: 12|12|123
        Assert.Equal("12|12|123", await Run("""
            function viaArray(a: Array<any>): string { let s = ""; for (const v of a) s += v; return s; }
            function viaReadonly(a: readonly any[]): string { let s = ""; for (const v of a) s += v; return s; }
            function viaRest(...a: any[]): string { let s = ""; for (const v of a) s += v; return s; }
            export function main(): string {
              return [viaArray([1, 2]), viaReadonly([1, 2]), viaRest(1, 2, 3)].join("|");
            }
            """));
    }

    [Fact]
    public async Task AnyArray_JsonParseResult_BreakContinueNestedAndDestructuring()
    {
        // node: 1.3.|a1b2|7
        Assert.Equal("1.3.|a1b2|7", await Run("""
            export function main(): string {
              const a: any[] = JSON.parse("[1,2,3]");
              let s = "";
              for (const v of a) { if (v === 2) continue; s += v + "."; }
              const pairs: any[] = [["a", 1], ["b", 2]];
              let t = "";
              for (const [k, n] of pairs) t += k + n;
              const grid: any[] = [[1, 2], [4]];
              let sum = 0;
              outer: for (const row of grid) { for (const v of row) { if (v > 100) break outer; sum += v; } }
              return s + "|" + t + "|" + sum;
            }
            """));
    }

    [Fact]
    public async Task AnyArray_ClosureCapturesTheLoopVariable()
    {
        // node: 0,1,2
        Assert.Equal("0,1,2", await Run("""
            export function main(): string {
              const a: any[] = [0, 1, 2];
              const fs: (() => any)[] = [];
              for (const v of a) fs.push(() => v);
              return fs.map(f => String(f())).join(",");
            }
            """));
    }

    [Fact]
    public async Task AnyArray_IsASnapshot_LikeEveryTypedArray()
    {
        // node prints 55; this VM iterates a snapshot of an array source (docs/lazy-for-of.md), as it already does for number[].
        const string body = """
            export function main(): string {
              const a: ANYTYPE[] = [1, 2];
              let n = 0;
              for (const x of a) { if (n < 3) a.push(x); n++; }
              return String(n) + String(a.length);
            }
            """;
        Assert.Equal("24", await Run(body.Replace("ANYTYPE", "any")));
        Assert.Equal("24", await Run(body.Replace("ANYTYPE", "number")));
    }

    [Fact]
    public void StringLiteral_AndTuple_StayCompileErrors()
    {
        Assert.Contains(Rt08Harness.Errors("""
            export function main(): string { let s = ""; for (const c of "ab") s += c; return s; }
            """), e => e.StartsWith("for...of requires an iterable value, got "));
        Assert.Contains(Rt08Harness.Errors("""
            export function main(): string { const t: [number, string] = [1, "b"]; let s = ""; for (const v of t) s += v; return s; }
            """), e => e.StartsWith("for...of requires an iterable value, got '[number, string]'"));
    }

    [Fact]
    public void AnyArray_HasNoCompileError()
    {
        Assert.Empty(Rt08Harness.Errors("""
            export function main(): string { const a: any[] = [1, 2]; let s = ""; for (const v of a) s += v; return s; }
            """));
    }
}
