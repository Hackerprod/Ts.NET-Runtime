using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97 / RT-93: checking recursive types against an interface ends, with the answer of tsc.
public sealed class RecursiveStructuralTests
{
    [Theory]
    // A function field that satisfies a recursive interface method.
    [InlineData("""
        interface I { next(): I; }
        class D { next: () => D = (): D => this; k: number = 1; }
        function f(x: I | D): string { return "ok"; }
        export function run(): string { return f(new D()); }
        """)]
    [InlineData("""
        interface I { next(): I; }
        class D { next: () => D = (): D => this; k: number = 1; }
        function f(x: I): string;
        function f(x: D): string;
        function f(x: any): string { return "ok"; }
        export function run(): string { return f(new D()); }
        """)]
    [InlineData("""
        interface I { next(): I; }
        class D { next: () => D = (): D => this; }
        export function run(): string { const i: I = new D(); return i.next() === i ? "ok" : "no"; }
        """)]
    [InlineData("""
        interface N { parent(): N | null; }
        class D { parent: () => D | null = (): D | null => null; }
        export function run(): string { const n: N = new D(); return n.parent() === null ? "ok" : "no"; }
        """)]
    // The same shapes with methods.
    [InlineData("""
        interface I { next(): I; }
        class D { next(): D { return this; } }
        export function run(): string { const i: I = new D(); return i.next() === i ? "ok" : "no"; }
        """)]
    [InlineData("""
        interface I { next(): I; }
        class D { next(): D { return this; } k: number = 1; }
        function f(x: I | D): string { return "ok"; }
        export function run(): string { return f(new D()); }
        """)]
    // Recursive properties, and interfaces of one shape.
    [InlineData("""
        interface I { self: I | null; }
        class D { self: D | null = null; }
        export function run(): string { const i: I = new D(); return i.self === null ? "ok" : "no"; }
        """)]
    [InlineData("""
        interface A { next(): A; n: number }
        interface B { next(): B; n: number }
        function f(a: A): B { const b: B = a; return b; }
        export function run(): string { return "ok"; }
        """)]
    [InlineData("""
        interface A { child: A | null }
        interface B { child: B | null }
        function f(a: A): B { const b: B = a; return b; }
        export function run(): string { return "ok"; }
        """)]
    // Mutually recursive interfaces with many members: each pair is checked once.
    [InlineData("""
        interface A { a(): A; b(): B; c(): C; d(): E; e(): F }
        interface B { a(): B; b(): C; c(): E; d(): F; e(): A }
        interface C { a(): C; b(): E; c(): F; d(): A; e(): B }
        interface E { a(): E; b(): F; c(): A; d(): B; e(): C }
        interface F { a(): F; b(): A; c(): B; d(): C; e(): E }
        class D { a(): D { return this; } b(): D { return this; } c(): D { return this; } d(): D { return this; } e(): D { return this; } }
        export function run(): string { const x: A = new D(); const y: F = new D(); return "ok"; }
        """)]
    public async Task Accepted(string source) => Assert.Equal("ok", await RunAsync(("app.ts", source)));

    [Theory]
    // A member that does not fit, found after the recursive one.
    [InlineData("interface I { next(): I; k: string } class D { next: () => D = (): D => this; k: number = 1; } const i: I = new D();")]
    [InlineData("interface I { next(): I; k(): string } class D { next(): D { return this; } k(): number { return 1; } } const i: I = new D();")]
    // The failure is two steps into the recursion.
    [InlineData("interface I { n(): J } interface J { n(): I; k: string } class D { n(): E { return new E(); } } class E { n(): D { return new D(); } k: number = 1; } const i: I = new D();")]
    // Type arguments are erased, so a function field cannot be compared with a signature naming one.
    [InlineData("interface I<T> { map(f: (x: T) => T): I<T> } class D { map: (f: (x: number) => number) => D = (f: (x: number) => number): D => this; } const i: I<number> = new D();")]
    // tsc compares the parameter of a method in both directions; for a field only one is taken.
    [InlineData("interface I { eq(o: I): boolean } class D { eq: (o: D) => boolean = (o: D): boolean => true; } const i: I = new D();")]
    // Asked again after it failed under an assumption.
    [InlineData("interface I { a(): J; k: string } interface J { b(): I } class D { a(): E { return new E(); } k: number = 1; } class E { b(): D { return new D(); } } const j: J = new E();")]
    public async Task Rejected(string source)
    {
        var failure = await BuildErrorAsync(("app.ts", source + "\nexport function run(): string { return \"\"; }"));
        Assert.Contains("cannot assign", failure);
    }
}
