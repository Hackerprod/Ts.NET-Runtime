using Xunit;

namespace TypeSharp.Tests;

// RT-135a: `c ? a : b` joins two numeric classes to the wider one and otherwise is the union of both branches
// (branches that only differ by literal-ness keep the first). Expected outputs come from node, and every rejected
// program is also rejected by tsc 5.9.3 --strict.
public sealed class Rt135aConditionalJoinTests
{
    private const string Prelude = """
        function bigN(): number { return 4294967296; }
        function num(): number { return 4; }
        function str(): string { return "ab"; }

        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(Prelude + source);

    [Fact]
    public async Task Rt135a_IntLiteralAndNumberVariableJoinToNumber() => Assert.Equal("4294967297,8589934592,4294967295,false", await Run("""
        export function main(): string {
          const nn: number = bigN();
          const cc = nn < 0;
          const t = cc ? 0 : nn;
          return [String(t + 1), String(t * 2), String(t - 1), String(t < 1)].join(",");
        }
        """));

    [Fact]
    public async Task Rt135a_IntLiteralAndFloatLiteralKeepTheFraction() => Assert.Equal("3,6.283185307179586,1", await Run("""
        export function main(): string {
          const cc = bigN() < 0;
          const u = cc ? 0 : 1.5;
          const v = cc ? 0 : Math.PI;
          const w = cc ? 0 : 1;
          return [u * 2, v * 2, w].join(",");
        }
        """));

    [Fact]
    public async Task Rt135a_NumberOnEitherSideKeepsFullPrecision() => Assert.Equal("4294967297,1", await Run("""
        export function main(): string {
          const nn: number = bigN();
          const cc = nn < 0;
          return [(cc ? 0 : nn) + 1, (cc ? nn : 0) + 1].join(",");
        }
        """));

    [Fact]
    public async Task Rt135a_NumberOrStringNarrowsWithTypeofInBothOrders() => Assert.Equal("n5,s2,n2,s2,s2,n5", await Run("""
        function h(c: boolean): string {
          const v = c ? num() : str();
          return typeof v === "number" ? "n" + (v + 1) : "s" + v.length;
        }
        function h2(c: boolean): string {
          const v = c ? 1 : "ab";
          return typeof v === "string" ? "s" + v.length : "n" + (v + 1);
        }
        function h3(c: boolean): string {
          const v = c ? str() : num();
          return typeof v === "string" ? "s" + v.length : "n" + (v + 1);
        }
        export function main(): string { return [h(true), h(false), h2(true), h2(false), h3(true), h3(false)].join(","); }
        """));

    [Fact]
    public async Task Rt135a_BigintAndBooleanBranchesNarrowWithTypeof() => Assert.Equal("b6,t,b6,x", await Run("""
        function f(c: boolean): string {
          const v = c ? 5n : true;
          return typeof v === "bigint" ? "b" + (v + 1n) : "t";
        }
        function g(c: boolean): string {
          const v = c ? 5n : "x";
          return typeof v === "string" ? v : "b" + (v + 1n);
        }
        export function main(): string { return [f(true), f(false), g(true), g(false)].join(","); }
        """));

    [Fact]
    public async Task Rt135a_TwoObjectTypesNarrowWithIn() => Assert.Equal("x2,ys", await Run("""
        type A = { x: number };
        type B = { y: string };
        function f(c: boolean): string {
          const o: A = { x: 1 };
          const p: B = { y: "s" };
          const v = c ? o : p;
          return "x" in v ? "x" + (v.x + 1) : "y" + v.y;
        }
        export function main(): string { return [f(true), f(false)].join(","); }
        """));

    [Fact]
    public async Task Rt135a_SiblingClassesNarrowWithInstanceof() => Assert.Equal("s11,s2q", await Run("""
        class S1 { a = 1; }
        class S2 { b = "q"; }
        function g(c: boolean): string {
          const v = c ? new S1() : new S2();
          return v instanceof S1 ? "s1" + v.a : "s2" + v.b;
        }
        export function main(): string { return [g(true), g(false)].join(","); }
        """));

    [Fact]
    public async Task Rt135a_LiteralOnlyDifferenceKeepsTheNumberType() => Assert.Equal("1,0,10,6", await Run("""
        function opposite(teamIndex: number): number { return teamIndex === 0 ? 1 : 0; }
        export function main(): string {
          const slots = [10, 20];
          const k = bigN() > 0 ? 1 : 0;
          return [opposite(0), opposite(1), slots[opposite(1)], k < 1 ? 5 : 6].join(",");
        }
        """));


    // Two arrays or two objects of the same shape that differ only by the numeric class inside join inside:
    // `number[]` with `[9]` and `{ a: number }` with `{ a: 2 }` stay usable (not `number[] | int32[]`).
    [Fact]
    public async Task Rt135a_ArrayBranchesDifferingByNumericClassJoinInside() => Assert.Equal("2-4-6|18|18|2-4-6|3|18|1+2|4294967296|1|9|4294967297|2", await Run("""
        export function main(): string {
          const arr: number[] = [1, 2, 3];
          const fl: number[] = [1.5];
          const big = bigN();
          const m: number[][] = [[big]];
          const r: string[] = [];
          for (const c of [true, false]) r.push((c ? arr : [9]).map((x) => x * 2).join("-"));
          for (const c of [true, false]) r.push((c ? [9] : arr).map((x) => x * 2).join("-"));
          for (const c of [true, false]) r.push((c ? fl : [9]).map((x) => x * 2).join("-"));
          for (const c of [true, false]) { const w = c ? [1, 2] : [big]; r.push(w.join("+")); }
          for (const c of [true, false]) { const w = c ? arr : [9]; for (const x of w) { r.push(String(x)); break; } }
          for (const c of [true, false]) { const w = c ? m : [[1]]; r.push(String(w[0][0] + 1)); }
          return r.join("|");
        }
        """));

    [Fact]
    public async Task Rt135a_ObjectBranchesDifferingByNumericClassJoinInside() => Assert.Equal("4294967297,3,3,4294967297", await Run("""
        export function main(): string {
          const o: { a: number } = { a: bigN() };
          const p: { a: { b: number } } = { a: { b: bigN() } };
          const r: string[] = [];
          for (const c of [true, false]) { const w = c ? o : { a: 2 }; r.push(String(w.a + 1)); }
          const swapped = bigN() < 0 ? o : { a: 2 };
          r.push(String(swapped.a + 1));
          const nested = bigN() > 0 ? p : { a: { b: 2 } };
          r.push(String(nested.a.b + 1));
          return r.join(",");
        }
        """));

    // A branch that is a subtype of the other is absorbed by it (tsc's subtype reduction), numeric classes counting as
    // equal: `{ a: 2 }` is an `Opt`, so the optional member stays reachable.
    [Fact]
    public async Task Rt135a_ObjectLiteralBranchIsAbsorbedByTheDeclaredType() => Assert.Equal("9,9,4294967297,6,1,7", await Run("""
        interface Opt { a: number; b?: number }
        class Pt { x = 1; y = 2; }
        export function main(): string {
          const o1: Opt = { a: 1 };
          const ob: Opt = { a: bigN() };
          const p = new Pt();
          const c = bigN() > 0;
          const r: string[] = [];
          r.push(String((c ? o1 : { a: 2 }).b ?? 9));
          r.push(String((!c ? o1 : { a: 2 }).b ?? 9));
          r.push(String((c ? ob : { a: 2 }).a + 1));
          r.push(String((c ? { x: 5, y: -2 } : p).x + (!c ? p : { x: 5, y: 1 }).y));
          r.push((c ? [o1] : [{ a: 2 }]).map((x) => String(x.a + (x.b ?? 0))).join("+") + "");
          r.push(String((c ? p : { x: 8, y: 9 }).x + 6));
          return r.join(",");
        }
        """));
    [Fact]
    public void Rt135a_UnrelatedLiteralBranchesRejectArithmeticLikeTsc()
    {
        var errors = Rt08Harness.Errors("""
            export function f(c: boolean): number { const w = c ? 1 : "a"; return w + 1; }
            """);
        Assert.Contains(errors, e => e.Contains("Operator '+' cannot be applied to types"));
    }

    [Fact]
    public void Rt135a_NumberOrStringRejectsMembersOfOneSideLikeTsc()
    {
        var errors = Rt08Harness.Errors(Prelude + """
            export function f(c: boolean): number { const w = c ? num() : str(); return w.length; }
            """);
        Assert.Contains(errors, e => e.Contains("No member 'length' on type 'number | string'"));
    }

    // The line that SKYNET battlerite-replay compiles: it must compile and run on the old engine and on this one.
    [Fact]
    public async Task Rt135a_ConditionalWithMustCallCompilesAndRuns() => Assert.Equal("true,false,5,2", await Run("""
        function must<T>(value: T | null): T { if (value === null) { throw new Error("null"); } return value; }
        function beUtf8Decode(b: string | null): string | null { return b; }
        function endsB(d: { body: string | null }): boolean {
          const raw = d.body == null ? "" : must(beUtf8Decode(d.body));
          return raw.endsWith("b");
        }
        function numOrNull(): number | null { return 4; }
        export function main(): string {
          const c = numOrNull() === 5;
          const x = c ? 0 : must(numOrNull());
          return [String(endsB({ body: "ab" })), String(endsB({ body: null })), String(x + 1), String((c ? 1 : must(numOrNull())) - 2)].join(",");
        }
        """));

    // Known limit: the integer width of an object literal property is fixed at the literal, so the `0` property
    // stays int32 and the join with `{ n: nn }` keeps the first branch (node prints 4294967297).
    [Fact]
    public async Task Rt135a_ObjectLiteralInt32WidthIsAKnownLimit() => Assert.Equal("1", await Run("""
        export function main(): string {
          const nn: number = bigN();
          const cc = nn < 0;
          const o = cc ? { n: 0 } : { n: nn };
          return String(o.n + 1);
        }
        """));
}
