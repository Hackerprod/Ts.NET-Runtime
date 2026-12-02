using Xunit;

namespace TypeSharp.Tests;

// RT-46: a fresh array literal takes its element type from the declared type at fields, parameter
// defaults, assignments, `?:` / `??` / `||` branches and unions. Arrays stay invariant: a variable of
// type int32[] is still not assignable to number[].
public sealed class ArrayLiteralExpectedTypeTests
{
    private static Task<string> Run(string source) =>
        Rt08Harness.Run<string>("function J(a: any[]): string { return a.join(\",\"); }\n" + source);

    [Fact]
    public async Task InstanceReadonlyAndStaticFieldInitialisers()
    {
        Assert.Equal("1,2|1,2|3", await Run("""
            class M { v: number[] = [1, 2]; readonly r: number[] = [1, 2]; static s: number[] = [3]; }
            export function main(): string { const m = new M(); return m.v.join(",") + "|" + m.r.join(",") + "|" + M.s.join(","); }
            """));
    }

    [Fact]
    public async Task NestedNullableAndGenericFields()
    {
        Assert.Equal("2,1,2,1,2", await Run("""
            class M<T> { n: number[][] = [[1], [2]]; o: number[] | null = [1, 2]; v: number[] = [1, 2]; }
            export function main(): string { const m = new M<string>(); return J([m.n.length, m.n[0][0], m.o![1], m.v[0], m.v[1]]); }
            """));
    }

    [Fact]
    public async Task ParameterDefaults()
    {
        Assert.Equal("2,2", await Run("""
            class C { constructor(public v: number[] = [1, 2]) {} }
            function f(a: number[] = [1, 2]): number { return a.length; }
            export function main(): string { return J([f(), new C().v.length]); }
            """));
    }

    [Fact]
    public async Task AssignmentsToThisMemberAndVariable()
    {
        Assert.Equal("1,2|1,2|1,2", await Run("""
            class M { v: number[] = []; constructor() { this.v = [1, 2]; } }
            export function main(): string {
                const m = new M(); const k = new M(); k.v = [1, 2];
                let a: number[] = []; a = [1, 2];
                return m.v.join(",") + "|" + k.v.join(",") + "|" + a.join(",");
            }
            """));
    }

    [Fact]
    public async Task ConditionalAndNullishBranches()
    {
        Assert.Equal("1,2|3|1,2|7,8", await Run("""
            function pick(c: boolean): number[] { const r: number[] = c ? [1, 2] : [3]; return r; }
            function nn(x: number[] | null): number[] { return x ?? [7, 8]; }
            class M { v: number[] = pick(true).length > 5 ? [0] : [1, 2]; }
            export function main(): string {
                let a: number[] = []; a = pick(false).length === 1 ? [1, 2] : [9];
                return pick(true).join(",") + "|" + pick(false).join(",") + "|" + new M().v.join(",") + "|" + nn(null).join(",");
            }
            """));
    }

    [Fact]
    public async Task NullishAssignment()
    {
        Assert.Equal("7,8", await Run("""
            function g(x: number[] | null): number[] { let a: number[] = []; a = x ?? [7, 8]; return a; }
            export function main(): string { return g(null).join(","); }
            """));
    }

    [Fact]
    public async Task UnionOfArrayTypes()
    {
        Assert.Equal("1,2|a,b", await Run("""
            export function main(): string {
                const a: number[] | string[] = [1, 2];
                const b: number[] | string[] = ["a", "b"];
                return J([a]) + "|" + J([b]);
            }
            """));
    }

    [Fact]
    public async Task ElementsStayNumericNotInt32Specialised()
    {
        Assert.Equal("0.5,0.25", await Run("""
            class M { v: number[] = [1, 2]; }
            export function main(): string {
                const m = new M(); m.v.push(0.5);
                return J([m.v[2], m.v[2] / 2]);
            }
            """));
    }

    [Fact]
    public void MismatchesStillError()
    {
        Assert.NotEmpty(Rt08Harness.Errors("class M { v: string[] = [1]; }"));
        Assert.NotEmpty(Rt08Harness.Errors("class M { v: number[] = [1, 'a']; }"));
        Assert.NotEmpty(Rt08Harness.Errors("function f(a: string[] = [1]) {}"));
        Assert.NotEmpty(Rt08Harness.Errors("let a: string[] = []; a = [1];"));
        Assert.NotEmpty(Rt08Harness.Errors("let a: string[] = []; a = true ? [1] : [2];"));
        Assert.NotEmpty(Rt08Harness.Errors("const a: number[] | string[] = [1, 'x'];"));
    }

    [Fact]
    public void ArraysStayInvariantForVariables()
    {
        Assert.NotEmpty(Rt08Harness.Errors("const a = [1, 2]; const b: number[] = a;"));
        Assert.NotEmpty(Rt08Harness.Errors("let b: number[] = []; const a: int32[] = [1]; b = a;"));
    }

    [Fact]
    public void ValidFormsHaveNoDiagnostics()
    {
        Assert.Empty(Rt08Harness.Errors("class M { v: number[] = [1, 2]; w: number[] = [1, 2.5]; static s: number[][] = [[1]]; }"));
        Assert.Empty(Rt08Harness.Errors("class M { v: number[] = []; constructor() { this.v = [1, 2]; } }"));
    }
}
