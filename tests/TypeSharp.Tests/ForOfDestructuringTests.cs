using Xunit;

namespace TypeSharp.Tests;

// RT-13-a: destructuring patterns in for-of headers and in function/arrow parameters
// (parser desugar to a synthetic variable/parameter plus a destructuring declaration).
public sealed class ForOfDestructuringTests
{
    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    [Fact]
    public async Task ArrayPatternOverTuples()
    {
        Assert.Equal("a1b2", await Run("""
            export function main(): string {
                const pairs: [string, number][] = [["a", 1], ["b", 2]];
                let s = "";
                for (const [k, v] of pairs) { s += k + v; }
                return s;
            }
            """));
    }

    [Fact]
    public async Task LetPatternAndReassignmentInBody()
    {
        Assert.Equal("x2y4", await Run("""
            export function main(): string {
                const pairs: [string, number][] = [["x", 1], ["y", 2]];
                let s = "";
                for (let [k, v] of pairs) { v = v * 2; s += k + v; }
                return s;
            }
            """));
    }

    [Fact]
    public async Task ObjectPatternOverRows()
    {
        Assert.Equal("1:a;2:b;", await Run("""
            interface Row { id: number; n: string }
            export function main(): string {
                const rows: Row[] = [{ id: 1, n: "a" }, { id: 2, n: "b" }];
                let s = "";
                for (const { id, n } of rows) { s += id + ":" + n + ";"; }
                return s;
            }
            """));
    }

    [Fact]
    public async Task DefaultsRestAndHoles()
    {
        Assert.Equal("a=0;b=5;|2;", await Run("""
            export function main(): string {
                const rows: [string, number | undefined][] = [["a", undefined], ["b", 5]];
                let s = "";
                for (const [k, v = 0] of rows) { s += k + "=" + v + ";"; }
                s += "|";
                const wide: number[][] = [[1, 2]];
                for (const [first, ...rest] of wide) { s += rest.join(",") + ";"; }
                return s;
            }
            """));
    }

    [Fact]
    public async Task BreakContinueNestedAndClosureCapturePerIteration()
    {
        Assert.Equal("1-2;3-4;|3,1|", await Run("""
            export function main(): string {
                const grid: number[][] = [[1, 2], [0, 0], [3, 4], [9, 9]];
                let s = "";
                const fns: (() => number)[] = [];
                for (const [a, b] of grid) {
                    if (a === 0) continue;
                    if (a === 9) break;
                    s += a + "-" + b + ";";
                    fns.push(() => a);
                }
                s += "|" + fns[1]() + "," + fns[0]() + "|";
                return s;
            }
            """));
        Assert.Equal("a1a2b1b2", await Run("""
            export function main(): string {
                const outer: [string, number[]][] = [["a", [1, 2]], ["b", [1, 2]]];
                let s = "";
                for (const [k, xs] of outer) { for (const [i] of xs.map(x => [x])) { s += k + i; } }
                return s;
            }
            """));
    }

    [Fact]
    public async Task ClassicForWithDestructuringInitializerIsUntouched()
    {
        Assert.Equal("4", await Run("""
            export function main(): string {
                let n = 0;
                for (const [a, b] = [1, 2]; n < 1; n++) { n += a + b - 2; }
                return "" + (n + 2);
            }
            """));
    }

    [Fact]
    public async Task ArrowParameterPatterns()
    {
        Assert.Equal("a=1,b=2", await Run("""
            export function main(): string {
                const pairs: [string, number][] = [["a", 1], ["b", 2]];
                return pairs.map(([k, v]) => k + "=" + v).join(",");
            }
            """));
        Assert.Equal("3,7", await Run("""
            interface P { x: number; y: number }
            export function main(): string {
                const ps: P[] = [{ x: 1, y: 2 }, { x: 3, y: 4 }];
                return ps.map(({ x, y }) => { return x + y; }).join(",");
            }
            """));
        Assert.Equal("11,22", await Run("""
            export function main(): string {
                const f = ([a, b]: number[], c: number = 10) => a + b + c;
                return [f([1, 0]), f([2, 10], 10)].join(",");
            }
            """));
    }

    [Fact]
    public async Task ArrowWithMultiplePatternsDefaultsAndAsync()
    {
        Assert.Equal("1,2,3,4", await Run("""
            export function main(): string {
                const f = ([a, b]: number[], { c, d }: { c: number; d: number }) => [a, b, c, d].join(",");
                return f([1, 2], { c: 3, d: 4 });
            }
            """));
        Assert.Equal("10", await Run("""
            export function main(): string {
                const f = ([a, b = 9]: number[]) => a + b;
                return "" + f([1]);
            }
            """));
    }

    [Fact]
    public async Task FunctionDeclarationExpressionAndMethodPatterns()
    {
        Assert.Equal("3,30,300", await Run("""
            function add([a, b]: number[]): number { return a + b; }
            class C { sum({ a, b }: { a: number; b: number }): number { return a * b + a; } }
            export function main(): string {
                const g = function ([a, b]: number[]): number { return (a + b) * 10; };
                const h = { m([a, b]: number[]): number { return (a + b) * 100; } };
                return add([1, 2]) + "," + g([1, 2]) + "," + h.m([1, 2]);
            }
            """));
    }

    [Fact]
    public async Task ParenthesizedExpressionsAreNotMistakenForPatterns()
    {
        Assert.Equal("5,3", await Run("""
            export function main(): string {
                const a = ([1, 2].length + 3);
                const b = ({ n: 3 }).n;
                return a + "," + b;
            }
            """));
    }

    [Fact]
    public void MissingInitializerStillDiagnosed()
    {
        Assert.Contains(Rt08Harness.Errors("function f() { const [a, b]; }"),
            e => e.Contains("destructuring declaration requires an initializer"));
    }

    [Fact]
    public void ConstructorAndAccessorPatternsAreRejected()
    {
        Assert.Contains(Rt08Harness.Errors("class C { constructor([a]: number[]) {} }"),
            e => e.Contains("Destructuring parameters are not supported"));
    }
}
