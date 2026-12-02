using Xunit;

namespace TypeSharp.Tests;

// RT-41b: `??=`, `&&=` and `||=` lex and parse; the binder already desugars them to `x = x op y`.
public sealed class LogicalAssignmentTests
{
    private static Task<double> Body(string body) => Rt08Harness.Run<double>("export function main(): number { " + body + " }");

    [Fact]
    public async Task NullishAssignmentOnlyFillsAbsentValues()
    {
        Assert.Equal(3, await Body("let x: number | null = null; x ??= 3; return x ?? -1;"));
        Assert.Equal(1, await Body("let x: number | null = 1; x ??= 3; return x ?? -1;"));
        Assert.Equal(0, await Body("let x: number | null = 0; x ??= 3; return x ?? -1;"));
    }

    // RT-53: `||` / `&&` evaluate to an operand, so `||=` / `&&=` work on booleans, numbers, strings, members and indexes.
    [Fact]
    public async Task OrAssignmentOnBooleans()
    {
        Assert.Equal(1, await Body("let x: boolean = false; x ||= true; return x ? 1 : 0;"));
        Assert.Equal(0, await Body("let x: boolean = false; x ||= false; return x ? 1 : 0;"));
        Assert.Equal(1, await Body("let x: boolean = true; x ||= false; return x ? 1 : 0;"));
    }

    [Fact]
    public async Task AndAssignmentOnBooleans()
    {
        Assert.Equal(0, await Body("let x: boolean = true; x &&= false; return x ? 1 : 0;"));
        Assert.Equal(1, await Body("let x: boolean = true; x &&= true; return x ? 1 : 0;"));
        Assert.Equal(0, await Body("let x: boolean = false; x &&= true; return x ? 1 : 0;"));
    }

    [Fact]
    public async Task OrAssignmentOnNumbersStringsAndNullableArrays()
    {
        Assert.Equal(3, await Body("let n: number = 0; n ||= 3; return n;"));
        Assert.Equal(2, await Body("let n: number = 2; n ||= 3; return n;"));
        Assert.Equal(4, await Body("let n: number = 0; return (n ||= 4);"));
        Assert.Equal(1, await Body("let s: string = \"\"; s ||= \"z\"; return s === \"z\" ? 1 : 0;"));
        Assert.Equal(1, await Body("let s: string = \"a\"; s ||= \"z\"; return s === \"a\" ? 1 : 0;"));
        Assert.Equal(1, await Body("let a: number[] | null = null; a ||= []; return a === null ? 0 : 1;"));
    }

    [Fact]
    public async Task AndAssignmentOnNumbersStringsAndMembers()
    {
        Assert.Equal(0, await Body("let n: number = 0; n &&= 6; return n;"));
        Assert.Equal(6, await Body("let n: number = 2; n &&= 6; return n;"));
        Assert.Equal(1, await Body("let s: string = \"a\"; s &&= \"b\"; return s === \"b\" ? 1 : 0;"));
        Assert.Equal(1, await Body("let s: string = \"\"; s &&= \"b\"; return s === \"\" ? 1 : 0;"));
        Assert.Equal(46, await Body("const o: { c: number; d: number } = { c: 0, d: 2 }; o.c ||= 4; o.d &&= 6; return o.c * 10 + o.d;"));
        Assert.Equal(7, await Body("const r: Record<string, number> = { a: 0 }; r[\"a\"] ||= 7; return r[\"a\"];"));
    }

    // RT-53: replaces NonBooleanTargetIsATypeError. A mismatching right side is still a type error.
    [Fact]
    public void MismatchedRightSideIsStillATypeError()
    {
        Assert.Contains(Rt08Harness.Errors("let x: number = 0; x ||= \"s\";"), e => e.Contains("Cannot assign 'number | 's'' to variable of type 'number'"));
        Assert.Contains(Rt08Harness.Errors("let x: string = \"a\"; x &&= 5;"), e => e.Contains("to variable of type 'string'"));
        Assert.Empty(Rt08Harness.Errors("let x: number = 0; x ||= 3;"));
    }

    // Documented limit (RT-10): neither `x = x || d` nor `x ||= d` narrows `x` afterwards.
    [Fact]
    public void LogicalAssignmentDoesNotNarrowTheTarget() =>
        Assert.Contains(Rt08Harness.Errors("let x: number | null = null; x ||= 3; const y = x + 1;"), e => e.Contains("Operator '+'"));

    [Fact]
    public async Task MemberAndIndexTargets() =>
        Assert.Equal(15, await Body("""
            const o: { n?: number } = {};
            o.n ??= 5;
            const r: Record<string, number[]> = {};
            r["k"] ??= [];
            r["k"].push(10);
            return (o.n ?? 0) + r["k"][0];
            """));

    [Theory]
    [InlineData("const arr: number[] = [5, 2]; let i = 0; arr[i++] ??= 1;")]
    [InlineData("const arr: (number | null)[] = [5, 2]; let i = 0; arr[i++] ||= true;")]
    [InlineData("function g(): { x?: number } { return {}; } g().x ??= 1;")]
    [InlineData("const o: { x?: number } = {}; function nx(): string { return 'x'; } o[nx()] ??= 5;")]
    [InlineData("let a: number | null = null; let b: { x?: number } = {}; (b = {}).x ??= 1;")]
    public void SideEffectingTargetsAreRejectedNotMiscompiled(string source) =>
        Assert.Contains(Rt08Harness.Errors(source), e => e.Contains("must not contain calls"));

    [Fact]
    public async Task PlainTargetsAndShortCircuitStayCorrect()
    {
        // The right side is only evaluated when the target is absent.
        Assert.Equal(5, await Rt08Harness.Run<double>("""
            let calls = 0;
            function v(): number { calls = calls + 1; return 9; }
            export function main(): number {
                const o: { x?: number } = { x: 5 };
                o.x ??= v();
                return (o.x ?? 0) + calls;
            }
            """));
        Assert.Equal(9, await Rt08Harness.Run<double>("""
            export function main(): number {
                const arr: (number | null)[] = [null, 2]; let i = 0;
                arr[i + 0] ??= 9;
                arr[i + 1] ??= 7;
                return (arr[0] ?? 0) + (arr[1] ?? 0) - 2;
            }
            """));
        Assert.Equal(0, await Body("let n = 0; const a: number[] = [5, 2]; a[n] += 1; return n + (a[0] - 6);"));
    }

    [Fact]
    public async Task OperatorsNeverSplitAnExpression()
    {
        Assert.Equal(3, await Body("const a: number | null = null; const b = a ?? 3; return b;"));
        Assert.Equal(1, await Body("const a = 1; const b = a && 1 || 0; return b ? 1 : 0;"));
        Assert.Equal(1, await Body("const a: number | null = null; return a == null ? 1 : 0;"));
    }
}
