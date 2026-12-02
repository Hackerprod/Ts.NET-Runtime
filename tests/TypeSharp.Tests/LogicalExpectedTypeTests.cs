using Xunit;

namespace TypeSharp.Tests;

// RT-46 through RT-53: the expected type reaches a fresh array/object literal on the right of `||`, `&&` and `??`
// even when the left side narrows, in call arguments, and in `||=` / `&&=` / `??=`.
public sealed class LogicalExpectedTypeTests
{
    private const string G = "function g(x: number[]): number { return x.length; }\nfunction h(x: number[] | null): number { return x === null ? -1 : x.length; }\n";

    private static Task<double> Body(string body) => Rt08Harness.Run<double>(G + "export function main(): number { " + body + " }");

    [Fact]
    public async Task OrWithNarrowedLeftTypesTheFreshLiteralAgainstTheDeclaration()
    {
        Assert.Equal(2, await Body("const x: number[] | null = null; const a: number[] = x || [1, 2]; return a.length;"));
        Assert.Equal(3, await Body("const x: number[] | null = [7, 8, 9]; const a: number[] = x || [1, 2]; return a.length;"));
        Assert.Equal(2, await Body("const x: number[] | null = null; function r(): number[] { return x || [1, 2]; } return r().length;"));
    }

    [Fact]
    public async Task AndWithNarrowedLeftTypesTheFreshLiteral()
    {
        Assert.Equal(2, await Body("const x: number[] | null = [1]; const a: number[] | null = x && [1, 2]; return a === null ? -1 : a.length;"));
        Assert.Equal(-1, await Body("const x: number[] | null = null; const a: number[] | null = x && [1, 2]; return a === null ? -1 : a.length;"));
    }

    [Fact]
    public async Task LogicalExpressionsAsCallArguments()
    {
        Assert.Equal(3, await Body("const a: number[] | null = null; return g(a || [1, 2, 3]);"));
        Assert.Equal(1, await Body("const a: number[] | null = [5]; return g(a || [1, 2, 3]);"));
        Assert.Equal(2, await Body("const a: number[] | null = null; return g(a ?? [1, 2]);"));
        Assert.Equal(2, await Body("const a: number[] | null = [1]; return h(a && [1, 2]);"));
        Assert.Equal(-1, await Body("const a: number[] | null = null; return h(a && [1, 2]);"));
        Assert.Equal(0, await Body("const a: number[] | null = null; return g(a || []);"));
    }

    [Fact]
    public async Task ConditionalAsCallArgument() =>
        Assert.Equal(2, await Body("const c = 1 > 0; return g(c ? [1, 2] : [3]);"));

    [Fact]
    public async Task OptionsStyleCallsWithNonEmptyDefaults()
    {
        Assert.Equal(3, await Rt08Harness.Run<double>("""
            interface Opts { items?: number[] }
            function g(x: number[]): number { return x.length; }
            function run(opts: Opts): number { return g(opts.items || [1, 2, 3]); }
            export function main(): number { return run({}) + run({ items: [] }) * 100; }
            """));
    }

    [Fact]
    public async Task LogicalAssignmentTypesTheFreshLiteralAgainstTheTarget()
    {
        Assert.Equal(1, await Body("let a: number[] | null = null; a ||= [4]; return (a ||= [4]).length;"));
        Assert.Equal(1, await Body("let a: number[] | null = null; return (a ??= [4]).length;"));
        Assert.Equal(2, await Body("let a: number[] | null = [1]; return (a &&= [4, 5]).length;"));
        Assert.Equal(2, await Body("const o: { items: number[] | null } = { items: null }; o.items ||= [3, 4]; return o.items === null ? -1 : o.items.length;"));
    }

    [Fact]
    public void MismatchesAreStillErrors()
    {
        Assert.Contains(Rt08Harness.Errors(G + "const a: number[] | null = null; g(a || [\"x\"]);"), e => e.Contains("Array element"));
        Assert.Contains(Rt08Harness.Errors("const x: number[] | null = null; const a: string[] = x || [1, 2];"), e => e.Contains("string[]"));
        // Arrays stay invariant: no int32[] -> number[] through an existing variable.
        Assert.Contains(Rt08Harness.Errors(G + "const b = [1, 2]; const a: number[] | null = null; g(a || b);"), e => e.Contains("Argument 1"));
    }
}
