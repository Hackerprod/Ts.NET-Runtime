using Xunit;

namespace TypeSharp.Tests;

// RT-39a: shorthand defaults in object patterns (`{ a = 5 }`); RT-39b: defaults fire only for undefined.
public sealed class ObjectPatternDefaultsTests
{
    private static Task<double> Num(string source) => Rt08Harness.Run<double>(source);
    private static Task<double> Body(string body) => Num("export function main(): number { " + body + " }");

    // ---- 39a: parsing and desugaring ------------------------------------------------------

    [Fact]
    public async Task ShorthandDefaultAppliesWhenAbsent()
    {
        Assert.Equal(5, await Body("const { a = 5 } = {} as { a?: number }; return a;"));
        Assert.Equal(1, await Body("const { a = 5 } = { a: 1 } as { a?: number }; return a;"));
    }

    [Fact]
    public async Task RenamedAndNestedDefaults()
    {
        Assert.Equal(3, await Body("const { a: x = 5, b: y = 7 } = { a: 1, b: 2 }; return x + y;"));
        Assert.Equal(3, await Body("const { a: { b = 3 } = {} } = {} as { a?: { b?: number } }; return b;"));
        Assert.Equal(1, await Body("const { a: { b = 3 } = {} } = { a: { b: 1 } } as { a?: { b?: number } }; return b;"));
        Assert.Equal(4, await Body("const { a: { b = 4 } } = { a: {} } as { a: { b?: number } }; return b;"));
    }

    [Fact]
    public async Task MixedShorthandAndRest() =>
        Assert.Equal(1 + 2 + 5, await Body("const { a = 1, b = 2, ...rest } = { c: 5 } as { a?: number, b?: number, c: number }; return a + b + rest.c;"));

    [Fact]
    public async Task LaterDefaultsSeeEarlierBindings() =>
        Assert.Equal(12, await Body("const { a = 1, b = a + 1 } = {} as { a?: number, b?: number }; return a * 10 + b;"));

    [Fact]
    public async Task DefaultIsLazy() =>
        Assert.Equal(117, await Num("""
            let n = 0;
            function d(): number { n = n + 1; return 100; }
            export function main(): number {
                const { a = d(), b = d() } = { a: 17 } as { a?: number, b?: number };
                return a + n * 100 - 100 + (b - 100) + 100 - 100 + 100;
            }
            """));

    [Fact]
    public async Task ParameterPatternDefaults()
    {
        Assert.Equal(12, await Num("""
            function f({ a, b = 2 }: { a: number, b?: number }): number { return a * 10 + b; }
            export function main(): number { return f({ a: 1 }); }
            """));
        Assert.Equal(32, await Num("""
            const f = ({ a, b = 2 }: { a: number, b?: number }) => a * 10 + b;
            export function main(): number { return f({ a: 3 }); }
            """));
        Assert.Equal(7, await Num("""
            interface Opts { a?: number, b?: number }
            function f({ a = 1, b }: Opts = {}): number { return (b ?? 0) + a; }
            export function main(): number { return f() + f({ b: 5 }); }
            """));
        Assert.Equal(12, await Num("""
            function f({ a = 1, b = 2 } = {}): number { return a * 10 + b; }
            export function main(): number { return f(); }
            """));
    }

    [Fact]
    public async Task ForOfHeaderDefaults()
    {
        Assert.Equal(10, await Body("let s = 0; for (const { a = 9 } of [{ a: 1 }, {}] as { a?: number }[]) s += a; return s;"));
        Assert.Equal(8, await Body("let s = 0; const rows: [string, number | undefined][] = [['a', undefined], ['b', 3]]; for (const [k, v = 5] of rows) s += v; return s;"));
    }

    [Fact]
    public async Task AssignmentPatternDefaults() =>
        Assert.Equal(3, await Body("let x = 0; let y = 0; ({ x = 1, y = 2 } = {} as { x?: number, y?: number }); return x + y;"));

    [Fact]
    public async Task DefaultsSupportAbsentRecordJsonAndClassFields()
    {
        Assert.Equal(5, await Body("const r: Record<string, number> = {}; const { a = 5 } = r; return a;"));
        Assert.Equal(5, await Body("""const { a = 5 } = JSON.parse("{}"); return a;"""));
        Assert.Equal(5, await Num("""
            class C { a?: number; }
            export function main(): number { const { a = 5 } = new C(); return a; }
            """));
    }

    // ---- 39b: only undefined triggers the default ---------------------------------------

    [Fact]
    public async Task ExplicitUndefinedTriggersDefaultButFalsyValuesDoNot()
    {
        Assert.Equal(5, await Body("const { a = 5 } = { a: undefined } as { a?: number }; return a;"));
        Assert.Equal(0, await Body("const { a = 5 } = { a: 0 }; return a;"));
        Assert.Equal(0, await Body("""const { a = "x" } = { a: "" }; return a.length;"""));
        Assert.Equal(1, await Body("const { a = true } = { a: false }; return a ? 0 : 1;"));
    }

    // Behaviour change: before RT-39b the default also replaced null (JS keeps null).
    [Fact]
    public async Task NullIsKeptNotReplacedByTheDefault()
    {
        Assert.Equal(99, await Body("const { a = 5 } = { a: null } as { a: number | null }; return a === null ? 99 : a;"));
        Assert.Equal(99, await Body("const { a: x = 5 } = { a: null } as { a: number | null }; return x === null ? 99 : x;"));
        Assert.Equal(99, await Body("const [x = 5] = [null] as (number | null)[]; return x === null ? 99 : x;"));
        Assert.Equal(99, await Body("""const { a = 5 } = JSON.parse('{"a":null}'); return a === null ? 99 : a;"""));
        Assert.Equal(99, await Body("let x: any = 0; ({ a: x = 5 } = { a: null } as { a: number | null }); return x === null ? 99 : x;"));
        Assert.Equal(99, await Num("""
            function f({ a = 5 }: { a: number | null }): number { return a === null ? 99 : a; }
            export function main(): number { return f({ a: null }); }
            """));
    }

    // RT-55 stage 3: destructuring a null/undefined source is a TypeError, like JavaScript (it used to yield the
    // default or null). The lenient option keeps the old reads.
    [Fact]
    public async Task DestructuringANullSourceThrowsTypeError() =>
        Assert.Equal(99, await Body("try { const { a = 5 } = null as any; return a; } catch (e: any) { return e instanceof TypeError ? 99 : 1; }"));

    [Fact]
    public async Task DestructuringANullSourceLenientOptionYieldsNull() =>
        Assert.Equal(99, await Rt08Harness.Run<double>(
            "export function main(): number { const { a = 5 } = null as any; return a === null ? 99 : a; }",
            throwOnNullishMemberRead: false));

    // ---- expression position --------------------------------------------------------------

    [Theory]
    [InlineData("const o = ({ a = 5 });")]
    [InlineData("function f(x: any) { return 1; } f({ a = 5 });")]
    [InlineData("const o = { a = 5, b: 2 };")]
    [InlineData("const o = [{ a = 5 }];")]
    public async Task ShorthandInitializerOutsideAPatternIsAParseError(string source)
    {
        // A parse error stops compilation before binding, so no cascading "Undefined symbol" appears.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Rt08Harness.Run<double>(source + " export function main(): number { return 0; }"));
        Assert.Contains("Invalid shorthand property initializer", ex.Message);
        Assert.DoesNotContain("Undefined symbol", ex.Message);
    }

    [Theory]
    [InlineData("const { a = 5 } = {} as { a?: number };")]
    [InlineData("const { a = 5, b: { c = 6 } = {} } = {} as { a?: number, b?: { c?: number } };")]
    [InlineData("function f({ a = 1 }: { a?: number } = {}) { return a; }")]
    [InlineData("const g = ({ a = 1 }: { a?: number }) => a;")]
    [InlineData("let x = 0; ({ x = 1 } = {} as { x?: number });")]
    [InlineData("for (const { a = 9 } of [] as { a?: number }[]) { }")]
    public void ShorthandInitializerInPatternsHasNoDiagnostics(string source) =>
        Assert.Empty(Rt08Harness.Errors(source));
}
