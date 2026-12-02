using Xunit;

namespace TypeSharp.Tests;

// RT-40: `undefined` (and `T | undefined`, `T?`) is accepted for parameters with a default or `?`.
public sealed class ParameterUndefinedDefaultTests
{
    private static Task<double> Num(string source) => Rt08Harness.Run<double>(source);

    [Fact]
    public async Task UndefinedUsesTheDefault() =>
        Assert.Equal(1, await Num("""
            function f(x: number = 1): number { return x; }
            export function main(): number { return f(undefined); }
            """));

    [Fact]
    public async Task UndefinedInTheMiddle() =>
        Assert.Equal(124, await Num("""
            function g(a: number, b: number = 2, c: number = 3): number { return a * 100 + b * 10 + c; }
            export function main(): number { return g(1, undefined, 4); }
            """));

    [Fact]
    public async Task UnionWithUndefinedArgument() =>
        Assert.Equal(12, await Num("""
            function g(a: number, b: number = 2): number { return a * 10 + b; }
            function h(): number | undefined { return undefined; }
            export function main(): number {
                const u: number | undefined = undefined;
                return g(1, u) === 12 && g(1, h()) === 12 ? 12 : 0;
            }
            """));

    [Fact]
    public async Task DefaultMayUseEarlierParameter() =>
        Assert.Equal(12, await Num("""
            function g(a: number, b: number = a + 1): number { return a * 10 + b; }
            export function main(): number { return g(1, undefined); }
            """));

    [Fact]
    public async Task ArrowFunction() =>
        Assert.Equal(1, await Num("""
            const f = (x: number = 1) => x;
            export function main(): number { return f(undefined); }
            """));

    [Fact]
    public async Task MethodsAndStaticMethods() =>
        Assert.Equal(34, await Num("""
            class C {
                m(x: number = 3): number { return x; }
                static s(x: number = 4): number { return x; }
            }
            export function main(): number { return new C().m(undefined) * 10 + C.s(undefined); }
            """));

    [Fact]
    public async Task ConstructorAndParameterProperties() =>
        Assert.Equal(12, await Num("""
            class C { constructor(public x: number = 1, public y: number = 2) { } sum(): number { return this.x * 10 + this.y; } }
            export function main(): number { return new C(undefined, undefined).sum(); }
            """));

    [Fact]
    public async Task SuperCallWithUndefined() =>
        Assert.Equal(5, await Num("""
            class B { constructor(public v: number = 5) { } }
            class D extends B { constructor() { super(undefined); } }
            export function main(): number { return new D().v; }
            """));

    [Fact]
    public async Task OptionalThenDefault() =>
        Assert.Equal(14, await Num("""
            function f(x?: number, y: number = 4): number { return (x ?? 1) * 10 + y; }
            export function main(): number { return f(undefined, undefined); }
            """));

    [Fact]
    public async Task OptionalPropertyValue() =>
        Assert.Equal(1, await Num("""
            interface O { a?: number }
            function f(x: number = 1): number { return x; }
            export function main(): number { const o: O = {}; return f(o.a); }
            """));

    [Fact]
    public async Task AnyArgumentStillAppliesDefaultOnlyForUndefined() =>
        Assert.Equal(1, await Num("""
            function f(x: number = 1): number { return x; }
            export function main(): number { const a: any = undefined; return f(a); }
            """));

    // The declared `T | undefined` is what the default is validated against; the body sees `T`.
    [Fact]
    public async Task UnionDeclaredParameterWithDefaultBodySeesT() =>
        Assert.Equal(1, await Num("""
            function f(x: number | undefined = 1): number { return x; }
            export function main(): number { return f(undefined); }
            """));

    // Regression guard: this idiom compiled before RT-40 and must keep compiling.
    [Fact]
    public async Task UnionDeclaredParameterWithUndefinedDefault() =>
        Assert.Equal(9, await Num("""
            function f(x: number | undefined = undefined): number { return x ?? 4; }
            function g(x: number | undefined = undefined): boolean { return x === undefined; }
            export function main(): number { return f() + f(undefined) + (g() && g(undefined) ? 1 : 0) + (g(3) ? 100 : 0); }
            """));

    [Fact]
    public void UndefinedDefaultKeepsUndefinedInTheBodyType()
    {
        Assert.Empty(Rt08Harness.Errors("function f(x: number | undefined = undefined): number | undefined { return x; }"));
        Assert.Contains(Rt08Harness.Errors("function f(x: number | undefined = undefined): number { return x; }"),
            e => e.Contains("Cannot return"));
    }

    [Fact]
    public void NullStaysRejected()
    {
        Assert.Contains(Rt08Harness.Errors("function f(x: number = 1): number { return x; } f(null);"),
            e => e.Contains("cannot assign 'null' to parameter 'x'"));
        Assert.Contains(Rt08Harness.Errors("function f(x: number = 1): number { return x; } const v: number | null | undefined = undefined; f(v);"),
            e => e.Contains("cannot assign"));
    }

    [Fact]
    public void RequiredParameterStillRejectsUndefined() =>
        Assert.Contains(Rt08Harness.Errors("function f(x: number): number { return x; } f(undefined);"),
            e => e.Contains("cannot assign 'undefined' to parameter 'x'"));

    [Fact]
    public void WrongRemainderStillRejected() =>
        Assert.Contains(Rt08Harness.Errors("function f(x: number = 1): number { return x; } const s: string | undefined = undefined; f(s);"),
            e => e.Contains("cannot assign 'string | undefined'"));

    [Fact]
    public void FunctionTypeParametersAreNotWidened()
    {
        Assert.Contains(Rt08Harness.Errors("""
            function f(x: number = 1): number { return x; }
            const c: (x: number) => number = f;
            c(undefined);
            """), e => e.Contains("cannot assign 'undefined'"));
        Assert.Empty(Rt08Harness.Errors("""
            const c: (x?: number) => number = (x: number = 1) => x;
            c(undefined);
            """));
    }

    // Overload resolution shares IsArgumentAssignableToParameter: compile-level only (overload
    // dispatch at runtime returns null on the base build too; see docs/lexer-patterns-records.md).
    [Fact]
    public void OverloadWithDefaultedParameterResolvesForUndefined() =>
        Assert.Empty(Rt08Harness.Errors("""
            function f(x: number = 1): number;
            function f(x: string): number;
            function f(x: any = 1): number { return 3; }
            const r: number = f(undefined);
            """));
}
