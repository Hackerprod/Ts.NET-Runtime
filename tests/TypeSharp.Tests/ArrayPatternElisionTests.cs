using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-67: elision in array destructuring patterns (`[, b]`, `[a, , c]`, `[, , x] = list`).
public sealed class ArrayPatternElisionTests
{
    private static Task<string> Run(string source) => RunAsync(("app.ts", source));
    private static Task<string?> Error(string source) => BuildErrorAsync(("app.ts", source));

    [Fact]
    public async Task DeclarationsSkipTheHoles()
    {
        Assert.Equal("20,10,30,30,2", await Run("""
            export function run(): string {
                const list = [10, 20, 30];
                const [, b] = list;
                const [a, , c] = list;
                const [, , x] = list;
                const nested: any = [0, [1, 2]];
                const [, [, y]] = nested;
                const [p, , ...r] = [10, 20, 30, 40];
                return b + "," + a + "," + c + "," + x + "," + y;
            }
            """));
    }

    [Fact]
    public async Task RestAfterAHoleSlicesFromItsIndex()
    {
        Assert.Equal("10|30,40|40", await Run("""
            export function run(): string {
                const [p, , ...r] = [10, 20, 30, 40];
                const [, , , last] = [10, 20, 30, 40];
                return p + "|" + r.join(",") + "|" + last;
            }
            """));
    }

    [Fact]
    public async Task DefaultsAroundHolesApplyToTheirOwnSlots()
    {
        Assert.Equal("9,8", await Run("""
            export function run(): string {
                const src: (number | undefined)[] = [undefined, 1, undefined];
                const [m = 9, , n = 8] = src;
                return m + "," + n;
            }
            """));
    }

    [Fact]
    public async Task TrailingCommasDoNotAddHoles()
    {
        Assert.Equal("10,20", await Run("""
            export function run(): string {
                const [q,] = [10, 20];
                const [a, , ] = [10, 20];
                const [, ,] = [1, 2, 3];
                const [, ] = [20, 1];
                return q + "," + [a, 20][1];
            }
            """));
    }

    [Fact]
    public async Task AssignmentFormSkipsHolesAndEvaluatesTheSourceOnce()
    {
        Assert.Equal("20,30,10|1|20", await Run("""
            let calls = 0;
            function src(): number[] { calls++; return [10, 20, 30]; }
            export function run(): string {
                let a = 0; let b = 0; let c = 0;
                [, a] = [10, 20, 30];
                [, , b] = [10, 20, 30];
                ([c, , ] = [10, 20, 30]);
                let d = 0;
                [, d] = src();
                return a + "," + b + "," + c + "|" + calls + "|" + d;
            }
            """));
    }

    [Fact]
    public async Task MemberExpressionTargetsAfterHoles()
    {
        Assert.Equal("20|3", await Run("""
            export function run(): string {
                const o = { x: 0 };
                const arr = [0, 0, 0];
                [, o.x] = [10, 20];
                [, , arr[1]] = [1, 2, 3];
                return o.x + "|" + arr[1];
            }
            """));
    }

    [Fact]
    public async Task ParametersAndArrowParametersAcceptHoles()
    {
        Assert.Equal("2|3|4|8", await Run("""
            function f([, b]: number[]): number { return b; }
            export function run(): string {
                const g = ([, , c]: number[]) => c;
                const h = (x: number, [, b]: number[]) => x + b;
                const k = async ([, b]: number[]) => b;
                return f([1, 2]) + "|" + g([1, 2, 3]) + "|" + h(1, [0, 3]) + "|" + [[1, 8]].map(([, y]) => y)[0];
            }
            """));
    }

    [Fact]
    public async Task ForOfHeadsAcceptHoles()
    {
        Assert.Equal("2,4|b,a", await Run("""
            export function run(): string {
                let nums = "";
                for (const [, v] of [[1, 2], [3, 4]]) nums += (nums === "" ? "" : ",") + v;
                const m = new Map<string, number>([["a", 1], ["b", 2]]);
                let keys = "";
                for (const [k] of m) keys += k;
                let vals = "";
                for (const [, v] of m) vals += v;
                const e: string[] = [];
                const pairs: [number, string][] = [[0, "b"], [0, "a"]];
                for (const [, k] of pairs) e.push(k);
                return nums + "|" + e.join(",");
            }
            """));
    }

    [Fact]
    public async Task TupleAndStringSourcesWork()
    {
        Assert.Equal("2|y", await Run("""
            export function run(): string {
                const t: [number, number, number] = [1, 2, 3];
                const [, b] = t;
                const [, ch] = "xy";
                return b + "|" + ch;
            }
            """));
    }

    [Fact]
    public async Task HoleOutsideAPatternIsStillTheOldError()
    {
        var message = await Error("""
            export function run(): string { const a = [1, , 2]; return String(a.length); }
            """);
        Assert.Contains("Unexpected token: Comma ','", message);
        Assert.DoesNotContain("Array holes", message);
    }

    [Fact]
    public async Task PlainSparseLiteralsOnTheRightOfAPatternStillError()
    {
        foreach (var body in new[]
        {
            "const [a] = [1, , 2]; return String(a);",
            "let a = 0; [a] = [1, , 2]; return String(a);",
            "let r = 0; for (const [a] of [[1, , 2]]) { r = a; } return String(r);",
            "const f = ([a]: number[]) => a; return String(f([1, , 2]));",
        })
        {
            var message = await Error($"export function run(): string {{ {body} }}");
            Assert.Contains("Unexpected token: Comma ','", message);
        }
    }

    [Fact]
    public async Task HoleInsideADefaultValueOfAPatternIsRejected()
    {
        // The parser discards the separator diagnostic of a literal inside a pattern, so the binder
        // must still reject the hole of a plain literal nested in a default value.
        foreach (var body in new[]
        {
            "const [a = [1, , 2]] = [undefined]; return String(a);",
            "let a: number[] = []; [a = [1, , 2]] = [undefined]; return String(a);",
            "const { a = [1, , 2] } = { a: undefined }; return String(a);",
        })
        {
            var message = await Error($"export function run(): string {{ {body} }}");
            Assert.True(message!.Contains("Array holes are only supported in destructuring patterns") ||
                message.Contains("Unexpected token: Comma ','"), message);
        }
        var parameter = await Error("function f([a = [1, , 2]]: any[]) { return a; } export function run(): string { return String(f([])); }");
        Assert.NotNull(parameter);
    }

    [Fact]
    public async Task HoleBesideANonTargetElementIsRejected()
    {
        Assert.NotNull(await Error("export function run(): string { const [a, , 1] = [1, 2, 3]; return String(a); }"));
        Assert.NotNull(await Error("export function run(): string { let a = 0; [a, , 1] = [1, 2, 3]; return String(a); }"));
    }
}
