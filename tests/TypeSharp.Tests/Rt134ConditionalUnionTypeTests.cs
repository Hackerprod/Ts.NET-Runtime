using Xunit;

namespace TypeSharp.Tests;

// RT-134: the type of `c ? a : b` is the union of both branches (`unknown` absorbs, `never` drops out)
// instead of one branch. Expected outputs come from node with TypeScript 5.9.3.
public sealed class Rt134ConditionalUnionTypeTests
{
    private const string Prelude = """
        function pick(s: Record<string, unknown>, n: string): unknown { return s[n]; }
        function h(v: unknown): unknown { return v; }
        function u(v: string | number | undefined): string | number | undefined { return v; }
        function us(v: string | undefined): string | undefined { return v; }
        function g<T>(x: T): T { return x; }
        function takeS(s: string): string { return "s" + s; }
        function takeN(n: number): number { return n + 1; }

        """;

    private static Task<string> Run(string source) => Rt08Harness.Run<string>(source);

    [Fact]
    public async Task Rt134_ReportedWaitedQueueGuard() => Assert.Equal("0 7 0 0", await Run(Prelude + """
        function f(body: Record<string, unknown> | null): number {
          const waited = body == null ? undefined : pick(body, "timeInQueue");
          return typeof waited === "number" && waited >= 0 && waited < 86400 ? Math.floor(waited) : 0;
        }
        export function main(): string { return [f(null), f({ timeInQueue: 7.5 }), f({ timeInQueue: -1 }), f({ timeInQueue: "x" })].join(" "); }
        """));

    [Fact]
    public async Task Rt134_StringParameterAfterGuard() => Assert.Equal("bad,7:tok,bad,bad", await Run(Prelude + """
        function refresh(userId: number, token: string): string { return userId + ":" + token; }
        function auth(body: Record<string, unknown> | null): string {
          const token = body == null ? undefined : pick(body, "refreshToken");
          if (body == null || typeof token !== "string" || token.length === 0) { return "bad"; }
          return refresh(7, token);
        }
        export function main(): string { return [auth(null), auth({ refreshToken: "tok" }), auth({ refreshToken: "" }), auth({ refreshToken: 5 })].join(","); }
        """));

    [Fact]
    public async Task Rt134_NumberPropertyAfterGuard() => Assert.Equal("0,3,0,0", await Run(Prelude + """
        function season(body: Record<string, unknown> | null): number {
          const seasonValue = body == null ? undefined : pick(body, "season");
          const o: { season: number } = { season: typeof seasonValue === "number" && Math.floor(seasonValue) === seasonValue ? seasonValue : 0 };
          return o.season;
        }
        export function main(): string { return [season(null), season({ season: 3 }), season({ season: 2.5 }), season({ season: "x" })].join(","); }
        """));

    [Fact]
    public async Task Rt134_AllRealShapes() => Assert.Equal("7:tok,tok,7,3,2,true", await Run("""
        function pick(s: Record<string, unknown>, n: string): unknown { return s[n]; }
        function bodyObject(x: number): Record<string, unknown> | null { return x > 0 ? { k: "tok", n: 7, season: 3, start: 2 } : null; }
        function safeId(v: unknown): number | null { return typeof v === "number" ? v : null; }
        function refresh(uid: number, token: string): string { return uid + ":" + token; }
        function validName(s: string): boolean { return s.length > 0; }
        function authCase(): string {
            const body = bodyObject(1);
            const token = body == null ? undefined : pick(body, "k");
            const userId = body == null ? null : safeId(pick(body, "n"));
            if (body == null || typeof token !== "string" || userId == null) { return "bad"; }
            return refresh(userId, token);
        }
        function nameCase(): string {
            const body = bodyObject(1);
            const name = body == null ? undefined : pick(body, "k");
            if (typeof name !== "string" || !validName(name)) { return "no"; }
            const wanted = name;
            return wanted;
        }
        function numCase(): string {
            const body = bodyObject(1);
            const value = body == null ? undefined : pick(body, "n");
            if (typeof value !== "number" || Math.floor(value) !== value || value < 0) { return "bad"; }
            if (value > 2147483647) { return "big"; }
            return String(value);
        }
        function seasonCase(): string {
            const body = bodyObject(1);
            const seasonValue = body == null ? undefined : pick(body, "season");
            const season = typeof seasonValue === "number" && Math.floor(seasonValue) === seasonValue ? seasonValue : 0;
            const o: { season: number } = { season: season };
            return String(o.season);
        }
        function startCase(): string {
            const body = bodyObject(1);
            const startValue = body == null ? undefined : pick(body, "start");
            const start = typeof startValue === "number" ? Math.max(0, Math.floor(startValue)) : 0;
            return String(start);
        }
        function filterCase(): string {
            const body = bodyObject(1);
            const season = body == null ? undefined : pick(body, "season");
            const team = { season: 3 };
            return String(typeof season !== "number" || team.season === season);
        }
        export function main(): string {
            return [authCase(), nameCase(), numCase(), seasonCase(), startCase(), filterCase()].join(",");
        }
        """));

    [Fact]
    public async Task Rt134_UndefinedOrNullAgainstUnknown() => Assert.Equal("-1,5,-1,5,-1,-1,5,-1,1,5,-1|s,z,-", await Run(Prelude + """
        function a(c: boolean, v: unknown): number { const w = c ? undefined : h(v); return typeof w === "number" && w >= 0 ? w : -1; }
        function b(c: boolean, v: unknown): number { const w = c ? h(v) : undefined; return typeof w === "number" && w >= 0 ? w : -1; }
        function d(c: boolean, v: unknown): number { const w = c ? null : h(v); return typeof w === "number" && w >= 0 ? w : -1; }
        function e(c: boolean, v: unknown): number { const w = c ? 1 : h(v); return typeof w === "number" && w >= 0 ? w : -1; }
        function f(c: boolean, v: unknown): string { const w = c ? "s" : h(v); return typeof w === "string" ? w : "-"; }
        export function main(): string {
          return [a(true, 5), a(false, 5), a(false, "z"), b(true, 5), b(false, 5), d(true, 5), d(false, 5), d(false, "z"), e(true, 9), e(false, 5), e(false, "z")].join(",") + "|" + [f(true, 1), f(false, "z"), f(false, 1)].join(",");
        }
        """));

    [Fact]
    public async Task Rt134_UndefinedAgainstUnions() => Assert.Equal("u,n2,s3,u,sx,u,u,sy,u,u", await Run(Prelude + """
        function a(c: boolean, v: string | number | undefined): string { const w = c ? undefined : u(v); return typeof w === "number" ? "n" + (w + 1) : typeof w === "string" ? "s" + w.length : "u"; }
        function b(c: boolean, v: string | undefined): string { const w = c ? us(v) : undefined; return typeof w === "string" ? takeS(w) : "u"; }
        function d(c: boolean, v: string | undefined): string { const w = c ? undefined : us(v); return typeof w === "string" ? takeS(w) : "u"; }
        export function main(): string {
          return [a(true, 1), a(false, 1), a(false, "abc"), a(false, undefined), b(true, "x"), b(true, undefined), b(false, "x"), d(false, "y"), d(false, undefined), d(true, "y")].join(",");
        }
        """));

    [Fact]
    public async Task Rt134_NestedConditionalsAndGenericHelper() => Assert.Equal("4,-1,4,-1,-1,6,-1,8,-1", await Run(Prelude + """
        function a(c: boolean, v: unknown): number { const w = c ? undefined : (c ? undefined : h(v)); return typeof w === "number" ? w : -1; }
        function b(c: boolean, d: boolean, v: unknown): number { const w = c ? undefined : (d ? h(v) : undefined); return typeof w === "number" ? w : -1; }
        function k(c: boolean, v: unknown): number { const w = c ? undefined : g(h(v)); return typeof w === "number" ? w : -1; }
        function m(c: boolean, v: unknown): number { const w = c ? undefined : g<unknown>(h(v)); return typeof w === "number" ? w : -1; }
        export function main(): string {
          return [a(false, 4), a(true, 4), b(false, true, 4), b(false, false, 4), b(true, true, 4), k(false, 6), k(true, 6), m(false, 8), m(false, "q")].join(",");
        }
        """));

    [Fact]
    public async Task Rt134_ConditionalAsArgumentAndPropertyValue() => Assert.Equal("5/s-,1/sab,1/s-|4,3,0", await Run(Prelude + """
        function p(c: boolean, v: unknown): string { const w = c ? undefined : h(v); return takeN(typeof w === "number" ? w : 0) + "/" + takeS(typeof w === "string" ? w : "-"); }
        function r(c: boolean, v: unknown): number { const w = c ? undefined : h(v); const o: { n: number; s: string } = { n: typeof w === "number" ? w : 0, s: typeof w === "string" ? w : "" }; return o.n + o.s.length; }
        export function main(): string { return [p(false, 4), p(false, "ab"), p(true, 1)].join(",") + "|" + [r(false, 4), r(false, "abc"), r(true, 1)].join(","); }
        """));

    [Fact]
    public async Task Rt134_SubtypeAndLiteralPairsKeepTheirType() => Assert.Equal("A,A,A,A|5.5,6|true", await Run(Prelude + """
        class A { name(): string { return "A"; } }
        class B extends A { b(): number { return 1; } }
        function f(c: boolean, a: A): string { const w = c ? new B() : a; return w.name(); }
        function g2(c: boolean, a: A): string { const w = c ? a : new B(); return w.name(); }
        function n(c: boolean): number { const x = c ? 1 : 2; let y = c ? 1 : 2; y = 5; return x / 2 + y; }
        function t(c: boolean): boolean { const x = c ? true : false; return x; }
        export function main(): string { return [f(true, new A()), f(false, new A()), g2(true, new A()), g2(false, new A())].join(",") + "|" + [n(true), n(false)].join(",") + "|" + t(true); }
        """));

    [Fact]
    public async Task Rt134_NullableAndLiteralBranchesAgainstUndefined() => Assert.Equal("p,U,q,-,-,none,x", await Run(Prelude + """
        function a(c: boolean, v: string | null): string { const w = c ? v : undefined; return w === undefined ? "U" : w === null ? "N" : w; }
        function b(c: boolean, v: string | null): string { const w = c ? undefined : v; return typeof w === "string" ? w : "-"; }
        function d(c: boolean): string { const w = c ? undefined : "x"; return w === undefined ? "none" : String(w); }
        export function main(): string { return [a(true, "p"), a(false, "p"), b(false, "q"), b(true, "q"), b(false, null), d(true), d(false)].join(","); }
        """));

    private static void AssertError(string source, string expected)
    {
        var errors = Rt08Harness.Errors(Prelude + source);
        Assert.Contains(errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void Rt134_OptionalNumberPlusNumberIsRejected() => AssertError("""
        function f(c: boolean): string { const w = c ? 1 : undefined; return String(w + 1); }
        """, "Operator '+' cannot be applied to types '1 | undefined' and '1'");

    [Fact]
    public void Rt134_UnknownBranchIsNotAssignableToString() => AssertError("""
        function f(c: boolean): string { const w = c ? undefined : h(1); return takeS(w); }
        """, "Argument 1: cannot assign 'unknown' to parameter 's' of type 'string'");

    [Fact]
    public void Rt134_UnknownBranchPlusNumberIsRejected() => AssertError("""
        function f(c: boolean): number { const w = c ? undefined : h(1); return w + 1; }
        """, "Operator '+' cannot be applied to types 'unknown' and '1'");

    [Fact]
    public void Rt134_NullAgainstUnknownIsUnknownNotNullableUnknown() => AssertError("""
        function f(c: boolean): number { const w = c ? null : h(1); return takeN(w); }
        """, "Argument 1: cannot assign 'unknown' to parameter 'n' of type 'number'");

    [Fact]
    public void Rt134_MemberOfOptionalNumberIsRejected() => AssertError("""
        function f(c: boolean): string { const w = c ? undefined : 5; return w.toFixed(1); }
        """, "No member 'toFixed' on type 'undefined | 5'");

    [Fact]
    public void Rt134_ElseBranchOfTypeofStaysUnknown() => AssertError("""
        function f(c: boolean, v: unknown): number { const w = c ? undefined : h(v); if (typeof w === "number") { return w; } return w; }
        """, "Cannot return 'unknown' from function returning 'number'");
}
