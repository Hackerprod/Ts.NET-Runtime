using Xunit;

namespace TypeSharp.Tests;

// RT-53: `a || b` and `a && b` evaluate to an operand (the runtime always did), so their static type is
// Truthy(a) | b and Falsy(a) | b instead of bool.
public sealed class LogicalOperandTypeTests
{
    private static Task<double> Body(string body) => Rt08Harness.Run<double>("export function main(): number { " + body + " }");

    private static Task<string> Text(string body) => Rt08Harness.Run<string>("export function main(): string { " + body + " }");

    [Fact]
    public async Task OrKeepsTheNumberOperand()
    {
        Assert.Equal(5, await Body("const a: number = 0; return a || 5;"));
        Assert.Equal(3, await Body("const a: number = 3; return a || 5;"));
        Assert.Equal(5, await Body("const a: int32 = 0; return a || 5;"));
        Assert.Equal(5, await Body("const a: number = NaN; return a || 5;"));
        Assert.Equal(5, await Body("const a: number = -0; return a || 5;"));
        Assert.Equal(6, await Body("const a: number = 0; const n = a || 5; return n + 1;"));
    }

    [Fact]
    public async Task OrKeepsTheStringOperand()
    {
        Assert.Equal("x", await Text("const a: string = \"\"; return a || \"x\";"));
        Assert.Equal("a", await Text("const a: string = \"a\"; return a || \"x\";"));
        Assert.Equal("anon", await Text("const a: string | null = null; return a || \"anon\";"));
        Assert.Equal("0", await Text("const a: string = \"0\"; return a || \"x\";"));
    }

    [Fact]
    public async Task OrWithNullableArrayAndEmptyLiteral()
    {
        Assert.Equal(1, await Body("const x: number[] | null = null; const a = x || []; a.push(1); return a.length;"));
        Assert.Equal(2, await Body("const x: number[] | null = [4, 5]; const a = x || []; return a.length;"));
        Assert.Equal(0, await Body("const x: number[] = []; const a = x || [9]; return a.length + 0;"));
    }

    [Fact]
    public async Task OrChainTakesTheFirstTruthyOperand()
    {
        Assert.Equal(7, await Body("const a: number = 0; const b: number = 0; const c: number = 7; return a || b || c;"));
        Assert.Equal("z", await Text("const a: string = \"\"; const b: string | null = null; return a || b || \"z\";"));
        Assert.Equal(4, await Body("const a: number = 0; const b: number = 4; return a || b || 9;"));
    }

    [Fact]
    public async Task AndKeepsTheFalsyOperandOrTheLastOne()
    {
        Assert.Equal(0, await Body("const a: number = 3; const b: number = 0; return a && b;"));
        Assert.Equal(0, await Body("const a: number = 0; const b: number = 5; return a && b;"));
        Assert.Equal(5, await Body("const a: number = 2; const b: number = 5; return a && b;"));
        Assert.Equal(9, await Body("const o: { n: number } | null = null; return (o && o.n) ?? 9;"));
        Assert.Equal(4, await Body("const o: { n: number } | null = { n: 4 }; return (o && o.n) ?? 9;"));
        Assert.Equal("yes", await Text("const a: number = 3; return (a > 0) && \"yes\" || \"no\";"));
    }

    [Fact]
    public async Task BooleanOperandsStayBoolean()
    {
        Assert.Equal(1, await Body("const a: number = 3; const r: boolean = a > 0 && a < 5; return r ? 1 : 0;"));
        Assert.Equal(1, await Body("const a: boolean = false; const b: boolean = true; const r: boolean = a || b; return r ? 1 : 0;"));
        Assert.Equal(0, await Body("const a: boolean = true; const b: boolean = false; const r: boolean = a && b; return r ? 1 : 0;"));
    }

    [Fact]
    public async Task TruthinessOfZeroEmptyStringNaNAndEmptyArray()
    {
        Assert.Equal(1, await Body("const a: number[] = []; const r = a || [1, 2]; return r.length + 1;"));
        Assert.Equal(1, await Body("const a: string = \"0\"; const r = a || \"x\"; return r === \"0\" ? 1 : 0;"));
        Assert.Equal(5, await Body("const a: any = 0; return a || 5;"));
        Assert.Equal(5, await Body("const a: any = \"\"; return a ? 0 : 5;"));
        Assert.Equal(5, await Body("const a: bigint = 0n; const r = a || 5n; return Number(r);"));
        Assert.Equal(3, await Body("const a: bigint = 3n; const r = a || 5n; return Number(r);"));
    }

    [Fact]
    public async Task OrOnUnionsAndLiteralUnions()
    {
        Assert.Equal("c", await Text("const k: 'a' | 'b' | undefined = undefined; const d: 'a' | 'b' | 'c' = k || 'c'; return d;"));
        Assert.Equal("a", await Text("const k: 'a' | 'b' | undefined = 'a'; const d: 'a' | 'b' | 'c' = k || 'c'; return d;"));
        Assert.Equal("number", await Text("const v: string | number = 0; const r = v || 5; return typeof r;"));
        Assert.Equal(5, await Body("const v: string | number = 0; const r = v || 5; return typeof r === \"number\" ? r : 0;"));
    }

    [Fact]
    public async Task OrAndAndOnNumberUnionsKeepTheWiderNumber()
    {
        // int32 || float64 is float64: no int32 wrap-around on the following arithmetic.
        Assert.Equal(2147483648, await Body("const a: int32 = 2147483647; const r = a || 0.5; return r + 1;"));
        Assert.Equal(3, await Body("const a: int32 = 0; const b: int32 = 3; const r = a || b; return r;"));
    }

    // Defect 1 of the review: fresh literal operands do not manufacture literal unions.
    [Fact]
    public async Task AndOrIdiomWithFreshLiteralsIsUsable()
    {
        Assert.Equal(3, await Body("const c = 1 > 0; const r = c && 1 || 2; return r * 3;"));
        Assert.Equal(6, await Body("const c = 1 < 0; const r = c && 1 || 2; return r * 3;"));
        Assert.Equal(2, await Body("const c = 1 > 0; const l = c && 'on' || 'off'; return l.length;"));
        Assert.Equal(3, await Body("const c = 1 < 0; const l = c && 'on' || 'off'; return l.length;"));
        Assert.Equal(6, await Body("const c = 1 < 0; const x = c ? 1 : 2; return x * 3;"));
    }

    // Folded unary literals are fresh literals too: widen by literal type, not by node kind.
    [Fact]
    public async Task AndOrIdiomWithSignedLiteralsIsUsable()
    {
        Assert.Equal(0, await Body("const c = 1 > 0; const r = c && -1 || -2; return r + 1;"));
        Assert.Equal(-3, await Body("const c = 1 < 0; const r = c && -1 || -2; return r + -1;"));
        Assert.Equal(-2, await Body("const c = 1 > 0; const r = c && -1 || -2; return r * 2;"));
        Assert.Equal(4, await Body("const c = 1 < 0; const r = c && -1 || -2; return r * -2;"));
        Assert.Equal(3, await Body("const c = 1 > 0; const r = c && +1 || +2; return r * 3;"));
        Assert.Equal(6, await Body("const c = 1 < 0; const r = c && +1 || +2; return r * 3;"));
        Assert.Equal(6, await Body("const c = 1 < 0; const r = c && (1) || (2); return r * 3;"));
        Assert.Equal(2, await Body("const c = 1 > 0; const l = c && -1 || -2; const m = c ? -1 : -2; return l * m * 2;"));
    }

    [Fact]
    public void DeclaredLiteralConstantKeepsItsLiteralType()
    {
        // `const A = 1; A || 2`: A is a declared literal-typed variable, so it is not widened (1 is truthy: result 1 | int32).
        Assert.Empty(Rt08Harness.Errors("const A = 1; const r: number = A || 2;"));
        Assert.NotEmpty(Rt08Harness.Errors("const A = 1; const r: string = A || 2;"));
    }

    [Fact]
    public async Task DeclaredLiteralTypedVariablesKeepTheirLiteral()
    {
        Assert.Equal("on", await Text("const A = 'on'; const B = 'off'; const flag: boolean = true; const r: 'on' | 'off' = flag && A || B; return r;"));
    }

    // Defect 2 of the review: `T?` (optional) must not add a literal null next to `undefined`.
    [Fact]
    public async Task AndOnOptionalMemberIsAssignableToItsNaturalType()
    {
        const string decl = "interface O { a: number; s?: string }\n";
        Assert.Equal("x", await Rt08Harness.Run<string>(decl + "function f(o: O | undefined): string | undefined { return o && o.s; } export function main(): string { return f({ a: 1, s: \"x\" }) ?? \"none\"; }"));
        Assert.Equal("none", await Rt08Harness.Run<string>(decl + "function f(o: O | undefined): string | undefined { return o && o.s; } export function main(): string { return f(undefined) ?? \"none\"; }"));
        Assert.Equal("none", await Rt08Harness.Run<string>(decl + "function f(o: O | null): string | undefined { return o && o.s; } export function main(): string { return f(null) ?? \"none\"; }"));
        Assert.Equal(3, await Rt08Harness.Run<double>(decl + "export function main(): number { const o: O | undefined = { a: 3 }; const r: number | undefined = o && o.a; return r ?? 0; }"));
        Assert.Equal(-1, await Rt08Harness.Run<double>(decl + "export function main(): number { const o: O | null = null; const r: number | null = o && o.a; return r ?? -1; }"));
        Assert.Equal(-1, await Rt08Harness.Run<double>(decl + "export function main(): number { const o: O | null | undefined = undefined; const r: number | null | undefined = o && o.a; return r ?? -1; }"));
    }

    [Fact]
    public async Task OrWithNullishRightOperandAssignsToNullableTargets()
    {
        Assert.Equal(7, await Body("const a: number = 7; const r: number | null = a || null; return r ?? 0;"));
        Assert.Equal(-1, await Body("const a: number = 0; const r: number | null = a || null; return r ?? -1;"));
        Assert.Equal(-1, await Body("const a: number = 0; const r: number | undefined = a || undefined; return r ?? -1;"));
    }

    [Fact]
    public async Task EnumOperands()
    {
        Assert.Equal(11, await Rt08Harness.Run<double>("""
            enum Level { None = 0, Low = 1 }
            function pick(l: Level): number { const r = l || Level.Low; return r === Level.Low ? 1 : 0; }
            export function main(): number { const z: any = 0; const o: any = 1; return pick(z) * 10 + pick(o); }
            """));
    }

    [Fact]
    public async Task OrOnBigIntIsAUnion() =>
        Assert.Empty(Rt08Harness.Errors("const a: bigint = 0n; const r = a || 5;"));

    [Fact]
    public void LogicalResultMismatchStillErrors()
    {
        Assert.Contains(Rt08Harness.Errors("const x: number = 0; const r: string = x || \"s\";"), e => e.Contains("number | string"));
        Assert.Contains(Rt08Harness.Errors("const x: number = 0; const r: number = x || \"s\";"), e => e.Contains("number | string"));
    }

    // Defect 6: an empty string literal used to print as '''.
    [Fact]
    public void EmptyStringLiteralPrintsReadably()
    {
        var errors = Rt08Harness.Errors("let s: string = \"\"; let n: number = 1; n = s && 5;");
        Assert.Contains(errors, e => e.Contains("\"\" | int32") || e.Contains("\"\" | number"));
        Assert.DoesNotContain(errors, e => e.Contains("'''"));
    }

    [Fact]
    public async Task ConditionsStayLenientForStrictPrimitives()
    {
        Assert.Equal(2, await Body("const u: int32 = 1; const v: int32 = 0; if (u && v) return 1; return 2;"));
        Assert.Equal(1, await Body("const u: int32 = 1; const v: int32 = 0; if (u || v) return 1; return 2;"));
        Assert.Equal(1, await Body("const u: int32 = 1; const v: int32 = 3; return (u && v) ? 1 : 0;"));
        Assert.Equal(3, await Body("const u: float64 = 1; let n = 0; while (u && n < 3) { n++; } return n;"));
    }

    // Documented limit (review item 4): a stored int32 result is not truthy-testable, like `if (u)` itself.
    [Fact]
    public void StoredStrictPrimitiveResultIsNotATruthyCondition() =>
        Assert.Contains(Rt08Harness.Errors("const u: int32 = 1; const v: int32 = 2; const both = u && v; if (both) { }"),
            e => e.Contains("Condition has type"));

    [Fact]
    public void NonOverlappingOperandsInsideConditionsStillCompile() =>
        Assert.Empty(Rt08Harness.Errors("function f(a: number[] | null, s: string): boolean { if (a && s) return true; return a != null || s.length > 0; }"));

    [Fact]
    public void NonLogicalConditionsAreStillValidated() =>
        Assert.Contains(Rt08Harness.Errors("const u: int32 = 1; if (u + 1) { }"), e => e.Contains("Condition has type"));
}
