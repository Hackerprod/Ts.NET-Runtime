using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97 / RT-93: checking recursive types against an interface ends, with the answer of tsc.
public sealed class RecursiveStructuralTests
{
    [Theory]
    // A function field beside a recursive interface, taken by the class itself.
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
    // A function field implements no method of a recursive interface.
    [InlineData("interface I { next(): I; } class D { next: () => D = (): D => this; } const i: I = new D();")]
    [InlineData("interface N { parent(): N | null; } class D { parent: () => D | null = (): D | null => null; } const n: N = new D();")]
    // Asked again after it failed under an assumption.
    [InlineData("interface I { a(): J; k: string } interface J { b(): I } class D { a(): E { return new E(); } k: number = 1; } class E { b(): D { return new D(); } } const j: J = new E();")]
    public async Task Rejected(string source)
    {
        var failure = await BuildErrorAsync(("app.ts", source + "\nexport function run(): string { return \"\"; }"));
        Assert.Contains("cannot assign", failure);
    }

    // Deeper than the stack of the compiling thread holds: the check goes on with more.
    [Fact]
    public async Task ALongChainOfInterfacesCompiles()
    {
        const int count = 3000;
        var source = new System.Text.StringBuilder();
        for (int i = 0; i < count; i++)
        {
            var last = i == count - 1;
            source.Append($"interface I{i} {{ v: number{(last ? "; leaf: string" : $"; next(): I{i + 1}")} }}\n");
            source.Append($"class C{i} {{ v: number = 1; " +
                (last ? "leaf: string = \"l\"; }\n" : $"next(): C{i + 1} {{ return new C{i + 1}(); }} }}\n"));
        }
        source.Append("export function run(): string { const x: I0 = new C0(); return \"ok\"; }");
        Assert.Equal("ok", await RunAsync(("app.ts", source.ToString())));
    }

    // RT-93: tsc reports TS2321 here too; the stack used to overflow, which ends the process.
    [Fact]
    public async Task ATooDeepComparisonIsAnError()
    {
        const int count = 150;
        var source = new System.Text.StringBuilder();
        for (int i = 0; i < count; i++)
        {
            string I(int k) => "I" + (i + k) % count;
            string C(int k) => "C" + (i + k) % count;
            var last = i == count - 1;
            source.Append($"interface {I(0)} {{ a(): {I(1)} | {I(2)}; b(): {I(3)} | {I(1)}; c(): {I(2)}" +
                (last ? "; k: string }\n" : " }\n"));
            source.Append($"class {C(0)} {{ a(): {C(1)} {{ return new {C(1)}(); }} " +
                $"b(): {C(2)} {{ return new {C(2)}(); }} c(): {C(3)} {{ return new {C(3)}(); }}" +
                (last ? " k: string = \"s\"; }\n" : " }\n"));
        }
        source.Append("export function run(): string { const x: I0 = new C0(); return \"\"; }");
        Assert.Contains("Excessive stack depth", await BuildErrorAsync(("app.ts", source.ToString())));
    }
}
