using Xunit;

namespace TypeSharp.Tests;

// RT-135b: hand-written regressions of the type of `a ?? b`. The differential test over Fixtures/NullishJoin (programs
// against tsc and node) is part of the shared harness: see Differential/DifferentialHarnessTests.cs and
// docs/differential-tests.md.
public sealed class Rt135bNullishDifferentialTests
{
    private const string Prelude = """
        function bigN(): number { return 4294967296; }
        function run<T>(f: () => T): T { return f(); }
        interface ShA { kind: string; area(): number }
        class SqA implements ShA { kind = "sq"; area(): number { return 4; } }
        function shv(): ShA { return { kind: "q", area: () => 3 }; }

        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + source);

    [Fact]
    public async Task Rt135b_NumberUndefinedWithBigValue() => Assert.Equal("4294967297|1|6", await Run("""
        function f(v: number | undefined): string { return String((v ?? 0) + 1); }
        export function main(): string { return [f(bigN()), f(undefined), f(5)].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_UnionStringNumberDefault() => Assert.Equal("n6|z!|d!", await Run("""
        function f(v: string | number | undefined): string {
          const w = v ?? "d";
          return typeof w === "number" ? "n" + (w + 1) : w + "!";
        }
        export function main(): string { return [f(5), f("z"), f(undefined)].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_LiteralWidening() => Assert.Equal("4294967297", await Run("""
        function f(a: number | undefined): string { let w = a ?? 0; w = 4294967296; return String(w + 1); }
        export function main(): string { return f(undefined); }
        """));

    [Fact]
    public async Task Rt135b_GenericGuardKeepsTheNonNullLeftForAnUnresolvedParameter() => Assert.Equal("AB|X", await Run("""
        function f(v: string | undefined): string { return (v ?? run(() => "ab")).toUpperCase(); }
        export function main(): string { return [f(undefined), f("x")].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_GenericBodyDeclaredTypeParameterIsNotSilent() => Assert.Equal("-1|4294967297|other|n|nonstr|X", await Run("""
        function a<T>(x: number | undefined, d: T): string { const r = x ?? d; return typeof r === "number" ? String(r + 1) : "-1"; }
        function b<T>(x: number | undefined, d: T): string { const r = x ?? d; return typeof r === "number" ? "n" : "other"; }
        function c<T>(x: string | undefined, d: T): string { const r = x ?? d; return typeof r === "string" ? r.toUpperCase() : "nonstr"; }
        export function main(): string {
          return [a<string>(undefined, "abc"), a<string>(bigN(), "abc"), b<string>(undefined, "abc"), b<string>(1, "abc"), c<number>(undefined, 5), c<number>("x", 5)].join("|");
        }
        """));

    [Fact]
    public async Task Rt135b_ContextualArrayAndObject() => Assert.Equal("-4294967296|2|0|2", await Run("""
        function o(v: { a: number[]; b?: string } | undefined): string { const w = v ?? { a: [4294967296] }; return String(w.b ?? "-") + w.a[0]; }
        function d(a: number[] | undefined): string { return String((a ?? ["x", "y"]).length); }
        function e(a: bigint[] | undefined): string { return String((() => a ?? [1n, 2n])().length); }
        function g(a: number[] | undefined, c: boolean): string { const w = (c ? a : undefined) ?? []; let n = 0; for (const x of w) { n += x; } return String(n); }
        export function main(): string { return [o(undefined), d(undefined), g([1, 2], false), e(undefined)].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_NonNullableLeftKeepsLeft() => Assert.Equal("4294967297|1", await Run("""
        function f(n: number): string { return String((n ?? 0) + 1); }
        export function main(): string { return [f(bigN()), f(0)].join("|"); }
        """));

    [Fact]
    public void Rt135b_AssignmentChecksTheAssignedValue()
    {
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number | undefined): void { let w0: number | undefined = a; w0 ??= null; }"));
        Assert.Empty(Rt08Harness.Errors("function f(a: number | undefined): void { let w0: number | undefined = a; w0 ??= 4294967296; }"));
    }

    [Fact]
    public async Task Rt135b_CollectionAnyArgumentsAreAbsorbed() => Assert.Equal("1|2", await Run("""
        function f(m: Set<number> | undefined): string { const w = m ?? new Set(); w.add(1); return String(w.size); }
        export function main(): string { return [f(undefined), f(new Set<number>([5]))].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_InterfaceAndImplementingClassAreOneType() => Assert.Equal("SQ4|Q3|SQ4", await Run("""
        function f(s: ShA | undefined): string { const w = s ?? new SqA(); return w.kind.toUpperCase() + w.area(); }
        function g(s: SqA | undefined, sh: ShA): string { const w = s ?? sh; return w.kind.toUpperCase() + w.area(); }
        export function main(): string { return [f(undefined), f(shv()), g(new SqA(), shv())].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_SpreadOnlyLiteralIsNotRejected() => Assert.Equal("d4|m6", await Run("""
        interface Cfg { retries: number; name: string }
        const DEF: Cfg = { retries: 3, name: "d" };
        function f(a: Cfg | undefined): string { const w = a ?? { ...DEF }; return w.name + (w.retries + 1); }
        export function main(): string { return [f(undefined), f({ retries: 5, name: "m" })].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_InterfaceMethodAgainstArrowLiteral() => Assert.Equal("r1|q1", await Run("""
        interface Hd { name: string; run(x: number): string }
        function f(a: Hd | undefined): string { const h = a ?? { name: "d", run: (x: number) => "r" + x }; return h.run(1); }
        export function main(): string { return [f(undefined), f({ name: "q", run: (x: number) => "q" + x })].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_TypeofNarrowsAUnionWithATypeParameter() => Assert.Equal("5|t", await Run("""
        function f<T>(x: number | T): string { return typeof x === "number" ? String(x + 1) : "t"; }
        export function main(): string { return [f<string>(4), f<string>("s")].join("|"); }
        """));

    [Fact]
    public async Task Rt135b_TypeofOnLiteralUnionWithATypeParameterKeepsTheFullWidth() => Assert.Equal("true|false|false;false|true|true;tr|tr|tr;true|false|false", await Run("""
        function eq<T>(x: 0 | T): string { if (typeof x === "number") { return String(x === 0); } return "T"; }
        function ne<T>(x: 0 | T): string { if (typeof x === "number") { return String(x !== 0); } return "T"; }
        function tr<T>(x: 0 | T): string { if (typeof x === "number") { return x ? "tr" : "fa"; } return "T"; }
        function neg<T>(x: 0 | T): string { if (typeof x !== "number") { return "T"; } return String(x === 0); }
        export function main(): string {
          return [[eq<number>(0), eq<number>(0.5), eq<number>(bigN())].join("|"), [ne<number>(0), ne<number>(0.5), ne<number>(bigN())].join("|"),
                  [tr<number>(1), tr<number>(0.5), tr<number>(bigN())].join("|"), [neg<number>(0), neg<number>(0.5), neg<number>(bigN())].join("|")].join(";");
        }
        """));

    [Fact]
    public void Rt135b_ArithmeticOnALiteralUnionWithATypeParameterIsRejectedNotTruncated()
    {
        Assert.NotEmpty(Rt08Harness.Errors("function f<T>(x: 1 | T): string { if (typeof x === \"number\") { return String(x + 1); } return \"T\"; }"));
        Assert.NotEmpty(Rt08Harness.Errors("function f<T>(x: 1 | T): number { return typeof x === \"number\" ? x * 100000 : -1; }"));
    }

    [Fact]
    public async Task Rt135b_TypeofOnNumberOrTypeParameterStillNarrows() => Assert.Equal("429496729600000|T|ab!|T", await Run("""
        function n<T>(x: number | T): string { if (typeof x === "number") { return String(x * 100000); } return "T"; }
        function s<T>(x: string | T): string { if (typeof x === "string") { return x + "!"; } return "T"; }
        export function main(): string { return [n<number>(bigN()), n<string>("a"), s<string>("ab"), s<number>(1)].join("|"); }
        """));
}
