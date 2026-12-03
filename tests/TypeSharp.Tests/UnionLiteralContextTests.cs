using Xunit;

namespace TypeSharp.Tests;

// RT-59: a fresh array or object literal takes its expected type through unions and optional
// parameters (`number[] | null`, `o?: number[] | null`, `number[] | string[]`), not only through a
// plain declared type. Wrong literals still error; variables stay invariant (RT-46).
public sealed class UnionLiteralContextTests
{
    private static Task<string> Run(string source) =>
        Rt08Harness.Run<string>("function J(a: any[]): string { return a.join(\",\"); }\n" + source);

    [Theory]
    [InlineData("number[] | null")]
    [InlineData("number[] | undefined")]
    [InlineData("number[] | undefined | null")]
    [InlineData("null | number[]")]
    [InlineData("Array<number> | null")]
    [InlineData("number[] | string[]")]
    [InlineData("string[] | null | number[]")]
    [InlineData("number[] | string")]
    public async Task ArrayLiteralArgumentToUnionParameter(string type)
    {
        Assert.Equal("3", await Run($$"""
            function f(a: {{type}}): number { return (a as any).length; }
            export function main(): string { return J([f([9, 8, 7])]); }
            """));
    }

    [Fact]
    public async Task OptionalParameterWithNullableArray()
    {
        Assert.Equal("2,0", await Run("""
            function f(o?: number[] | null): number { return o == null ? 0 : o.length; }
            export function main(): string { return J([f([1, 2]), f()]); }
            """));
    }

    [Fact]
    public async Task NestedAndStructuredUnionParameters()
    {
        Assert.Equal("2,3,2,1", await Run("""
            function a(x: number[][] | null): number { return x!.length; }
            function b(x: { a: number[] } | null): number { return x!.a.length + 1; }
            function c(x: Record<string, number[]> | null): number { return x!["k"].length; }
            function d(x: [number, string] | null): number { return x![0]; }
            export function main(): string { return J([a([[1], [2]]), b({ a: [4, 5] }), c({ k: [1, 2] }), d([1, "z"])]); }
            """));
    }

    [Fact]
    public async Task TwoParametersAndMethodAndLambda()
    {
        Assert.Equal("5,2,1", await Run("""
            class K { count(x: number[] | null, y: string[] | null): number { return x!.length + y!.length; } }
            function g(a: number[] | null, b: number[] | null): number { return a!.length + b!.length; }
            export function main(): string {
                const l = (x: number[] | null): number => x!.length;
                return J([new K().count([1, 2, 3], ["a", "b"]), g([1], [2]), l([1])]);
            }
            """));
    }

    [Fact]
    public async Task SuperCallArgument()
    {
        Assert.Equal("3", await Run("""
            class B { n: number; constructor(x: number[] | null) { this.n = x!.length; } }
            class D extends B { constructor() { super([1, 2, 3]); } }
            export function main(): string { return J([new D().n]); }
            """));
    }

    [Fact]
    public async Task DeclarationsReturnsAndLogicalArgumentsStillWork()
    {
        Assert.Equal("2,2,3", await Run("""
            function f(a: number[] | null): number { return a!.length; }
            function r(): number[] | null { return [1, 2]; }
            export function main(): string {
                const d: number[] | null = [1, 2];
                const n: number[] | null = null;
                return J([d.length, r()!.length, f(n || [1, 2, 3])]);
            }
            """));
    }

    [Fact]
    public async Task NarrowedTernaryBranchesKeepTheExpectedType()
    {
        Assert.Equal("1,2|7,8|2|9", await Run("""
            function d(a: number[] | null): number[] { const r: number[] = a == null ? [1, 2] : a; return r; }
            function e(a: number[] | null): number[] { return a != null ? a : [7, 8]; }
            function f(x: number[]): number { return x.length; }
            function g(a: number[] | null): number { return f(a == null ? [1, 2] : a); }
            function h(a: number[] | null): number { return a != null ? a[0] : 9; }
            export function main(): string { return d(null).join(",") + "|" + e(null).join(",") + "|" + g(null) + "|" + h(null); }
            """));
    }

    [Fact]
    public void NarrowedTernaryWrongLiteralStillErrors()
    {
        Assert.NotEmpty(Rt08Harness.Errors("function d(a: number[] | null): number[] { const r: number[] = a == null ? ['x'] : a; return r; }"));
        Assert.NotEmpty(Rt08Harness.Errors("function d(a: string[] | null): number[] { return a != null ? [1] : a; }"));
    }

    [Fact]
    public async Task ConstructorArgumentsTakeTheParameterTypes()
    {
        Assert.Equal("3,2,2,1,2,3", await Run("""
            class K { items: number[]; constructor(items: number[]) { this.items = items; } }
            class N { n: number; constructor(x: number[] | null) { this.n = x!.length; } }
            class R { n: number; constructor(x: number[][]) { this.n = x.length; } }
            class O { n: number; constructor(x: { a: number[] }) { this.n = x.a[0]; } }
            class P { constructor(public v: number[], public w?: string[] | null) {} }
            class L { n: number; constructor(f: (x: number) => number, xs: number[]) { this.n = f(xs[1]); } }
            export function main(): string {
                return J([new K([1, 2, 3]).items.length, new N([1, 2]).n, new R([[1], [2]]).n, new O({ a: [1, 2] }).n,
                    new P([1, 2]).v.length, new L((x) => x + 1, [1, 2]).n]);
            }
            """));
    }

    [Fact]
    public async Task BuiltinAndGenericConstructorsAreUnchanged()
    {
        Assert.Equal("2,8,1,a,2,2|e", await Run("""
            class Box<T> { v: T[]; constructor(v: T[]) { this.v = v; } }
            class MyErr extends Error {}
            export function main(): string {
                const u = new Uint8Array([8, 0]);
                const m = new Map<number, string>([[1, "a"]]);
                const s = new Set<number>([1, 2]);
                const b = new Box<number>([1, 2]);
                return J([u.length, u[0], m.size, m.get(1), s.size, b.v.length]) + "|" + new MyErr("e").message;
            }
            """));
    }

    [Fact]
    public void ConstructorWrongArgumentsStillError()
    {
        const string K = "class K { constructor(public items: number[]) {} } ";
        Assert.NotEmpty(Rt08Harness.Errors(K + "new K(['a']);"));
        Assert.NotEmpty(Rt08Harness.Errors(K + "new K({ a: 1 });"));
        Assert.NotEmpty(Rt08Harness.Errors(K + "new K();"));
        Assert.NotEmpty(Rt08Harness.Errors(K + "new K([1], [2]);"));
        Assert.NotEmpty(Rt08Harness.Errors(K + "new K(null);"));
        Assert.NotEmpty(Rt08Harness.Errors(K + "const s: int32[] = [1]; new K(s);"));
        Assert.NotEmpty(Rt08Harness.Errors("class N { constructor(x: number[] | null) {} } new N(['a']);"));
        Assert.Empty(Rt08Harness.Errors(K + "new K([1, 2.5]);"));
    }

    private const string Shapes = """
        interface A { k: "a"; v: number[]; }
        interface B { k: "b"; w: string; }
        interface C { x: number[]; }
        interface D { y: string[]; }
        type S = A | B;
        type T = C | D;
        """;

    [Fact]
    public async Task DiscriminatedObjectUnionPicksByLiteralValue()
    {
        Assert.Equal("2,z,1,2,2", await Run(Shapes + """

            function f(s: S): string { return s.k === "a" ? s.v.length + "" : s.w; }
            function g(s: S | null): string { return s!.k; }
            export function main(): string {
                const a: S = { k: "a", v: [1, 2] };
                const arr: S[] = [{ k: "a", v: [1] }, { k: "b", w: "x" }];
                return J([f({ k: "a", v: [1, 2] }), f({ k: "b", w: "z" }), g({ k: "a", v: [1] }).length, a.k === "a" ? a.v.length : 0, arr.length]);
            }
            """));
    }

    [Fact]
    public void WrongObjectLiteralsStillError()
    {
        Assert.NotEmpty(Rt08Harness.Errors(Shapes + "const s: S = { k: 'a', v: ['x'] };"));
        Assert.NotEmpty(Rt08Harness.Errors(Shapes + "const s: S = { k: 'b', v: [1] };"));
        Assert.NotEmpty(Rt08Harness.Errors(Shapes + "const s: S = { k: 'c', w: 'x' };"));
        Assert.NotEmpty(Rt08Harness.Errors(Shapes + "const s: S = { k: 'a', v: [1], extra: 1 };"));
        Assert.NotEmpty(Rt08Harness.Errors(Shapes + "function f(s: S) {} f({ k: 'a', v: ['x'] });"));
        Assert.NotEmpty(Rt08Harness.Errors(Shapes + "function f(s: T | null) {} f({ x: ['a'] });"));
        Assert.NotEmpty(Rt08Harness.Errors(Shapes + "function f(s: T | null) {} f({ z: [1] });"));
    }

    [Fact]
    public void ValidObjectUnionsHaveNoDiagnostics()
    {
        Assert.Empty(Rt08Harness.Errors(Shapes + "const s: S = { k: 'a', v: [1, 2] }; const t: S = { k: 'b', w: 'q' };"));
        Assert.Empty(Rt08Harness.Errors(Shapes + "function f(s: T | null) {} f({ x: [1] }); f({ y: ['a'] }); f(null);"));
    }

    [Fact]
    public async Task TupleUnionsPickTheMemberByArityAndPositions()
    {
        Assert.Equal("2,3,2,3,2,2,1", await Run("""
            type P = [number, string] | [number, string, boolean];
            function f(p: P): number { return p.length; }
            function g(p: [number, string] | number[]): number { return p.length; }
            function r(): [number, string] | [number] { return [1, "a"]; }
            export function main(): string {
                const t: [number, string] | [number] = [1, "a"];
                const u: [number, string] | [number] = [7];
                return J([f([1, "a"]), f([1, "a", true]), g([1, "a"]), g([1, 2, 3]), t.length, r().length, u.length]);
            }
            """));
    }

    [Fact]
    public void WrongTupleLiteralsStillError()
    {
        const string P = "type P = [number, string] | [number, string, boolean]; function f(p: P) {} ";
        Assert.NotEmpty(Rt08Harness.Errors(P + "f([1]);"));
        Assert.NotEmpty(Rt08Harness.Errors(P + "f(['a', 1]);"));
        Assert.NotEmpty(Rt08Harness.Errors(P + "f([1, 'a', 2]);"));
        Assert.NotEmpty(Rt08Harness.Errors(P + "f([1, 'a', true, 4]);"));
        Assert.NotEmpty(Rt08Harness.Errors("const t: [number, string] | [number] = ['a'];"));
    }

    // A literal that fits no member of a union of genuine (2+ element) tuples is rejected in
    // argument and constructor-argument position.
    [Fact]
    public void NoFittingTupleMemberIsRejectedInArguments()
    {
        const string U = "function f(t: [number, string] | [string, number]) {} ";
        Assert.NotEmpty(Rt08Harness.Errors(U + "f([1, 2]);"));
        Assert.NotEmpty(Rt08Harness.Errors(U + "f([]);"));
        Assert.NotEmpty(Rt08Harness.Errors(U + "f([1]);"));
        Assert.NotEmpty(Rt08Harness.Errors(U + "f([1, 'a', 3]);"));
        Assert.NotEmpty(Rt08Harness.Errors("class K { constructor(t: [number, string] | [string, number]) {} } new K([1, 2]);"));
        Assert.NotEmpty(Rt08Harness.Errors("class K { constructor(t: [number, string] | [string, number]) {} } new K([]);"));
        Assert.Empty(Rt08Harness.Errors(U + "f([1, 'a']); f(['a', 1]);"));
    }

    // `[T]` is a one-element tuple, not `T[]`: `[number, string] | [number]` accepts only a
    // length-1 or length-2 literal of the right element types, as tsc does.
    [Fact]
    public void SingleElementTupleIsARealOneTuple()
    {
        const string U = "function f(t: [number, string] | [number]) {} ";
        Assert.Empty(Rt08Harness.Errors(U + "f([1]); f([1, 'a']);"));
        Assert.NotEmpty(Rt08Harness.Errors(U + "f([1, 2]);"));
        Assert.NotEmpty(Rt08Harness.Errors(U + "f([]);"));
        Assert.NotEmpty(Rt08Harness.Errors(U + "f(['a']);"));
        Assert.NotEmpty(Rt08Harness.Errors(U + "f([1, 'a', 3]);"));
        Assert.NotEmpty(Rt08Harness.Errors("class K { constructor(t: [number, string] | [number]) {} } new K([1, 2]);"));
    }

    // RT-59 compile-compat tightening: constructor arguments are now checked against the
    // constructor parameter types, so three wrong programs that compiled before are rejected
    // (tsc rejects them too). Documented in docs/union-expected-types.md.
    [Fact]
    public void ConstructorArgumentTighteningIsPinned()
    {
        Assert.NotEmpty(Rt08Harness.Errors("interface P { a: number; b: string; } class K { constructor(p: P) {} } new K({ a: 1, b: 'x', c: 2 });"));
        Assert.NotEmpty(Rt08Harness.Errors("class K { constructor(f: (x: number) => number) {} } new K((x) => 'a');"));
        Assert.NotEmpty(Rt08Harness.Errors("class K { constructor(f: () => number[]) {} } new K(() => ['a']);"));
        Assert.Empty(Rt08Harness.Errors("interface P { a: number; b: string; } class K { constructor(p: P) {} } new K({ a: 1, b: 'x' });"));
        Assert.Empty(Rt08Harness.Errors("class K { constructor(f: (x: number) => number) {} } new K((x) => x + 1);"));
    }

    // Documented limits (docs/union-expected-types.md), pinned so a later fix is a conscious change.
    [Fact]
    public void KnownLimitsAreStillErrors()
    {
        // The literal is bound before overload selection, so it has no expected type.
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[]): void; function f(a: string[]): void; function f(a: any): void {} f([1, 2]);"));
        // Arrays of enum members are not accepted even in a plain declaration.
        Assert.NotEmpty(Rt08Harness.Errors("enum E { A, B } const a: E[] = [E.A];"));
    }

    [Fact]
    public void WrongLiteralsStillError()
    {
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[] | null) {} f(['a']);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: string[] | null) {} f([1]);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[] | undefined) {} f(['a', 'b']);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(o?: number[] | null) {} f(['a']);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[] | string[]) {} f([1, 'a']);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[][] | null) {} f([['a']]);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[]) {} f(null);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: { a: number[] } | null) {} f({ a: ['x'] });"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[] | null, b: number) {} f([1], 'x');"));
    }

    [Fact]
    public void VariablesStayInvariant()
    {
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[] | null) {} const s: int32[] = [1, 2]; f(s);"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: number[] | null) {} const s = [1, 2]; f(s);"));
    }

    [Fact]
    public void ValidFormsHaveNoDiagnostics()
    {
        Assert.Empty(Rt08Harness.Errors("function f(a: number[] | null) {} f([1, 2]); f(null);"));
        Assert.Empty(Rt08Harness.Errors("function f(o?: number[] | null) {} f([1]); f(); f(undefined);"));
    }
}
