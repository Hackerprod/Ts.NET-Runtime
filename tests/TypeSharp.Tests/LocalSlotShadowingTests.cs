using Xunit;

namespace TypeSharp.Tests;

/// <summary>RT-50: locals and capture boxes are keyed by symbol identity, so shadowed names get their own storage.</summary>
public sealed class LocalSlotShadowingTests
{
    private const string J = "function J(a: any[]): string { return a.join(\",\"); }\n";

    private static Task<string> Run(string body) => Rt08Harness.Run<string>(J + body);

    [Fact]
    public async Task BlockLocalDoesNotLeakIntoOuter() =>
        Assert.Equal("0", await Run("export function main(): string { let x = 0; { let x = 5; } return J([x]); }"));

    [Fact]
    public async Task BlockShadowSeesInnerThenOuter() =>
        Assert.Equal("5,0", await Run("export function main(): string { const out: number[] = []; let x = 0; { let x = 5; out.push(x); } out.push(x); return J(out); }"));

    [Fact]
    public async Task BlockShadowAssignmentDoesNotTouchOuter() =>
        Assert.Equal("7", await Run("export function main(): string { let x = 7; { let x = 5; x = x + 1; } return J([x]); }"));

    [Fact]
    public async Task NestedSameNameLoopsUncaptured() =>
        Assert.Equal("0,1", await Run("export function main(): string { const out: number[] = []; for (let i = 0; i < 2; i++) { for (let i = 10; i < 12; i++) { } out.push(i); } return J(out); }"));

    [Fact]
    public async Task SiblingSameNameLoops() =>
        Assert.Equal("0,1,0,1", await Run("export function main(): string { const out: number[] = []; for (let i = 0; i < 2; i++) { out.push(i); } for (let i = 0; i < 2; i++) { out.push(i); } return J(out); }"));

    [Fact]
    public async Task NestedSameNameLoopsWithClosures() =>
        Assert.Equal("0:10,0:11,1:10,1:11", await Run("export function main(): string { const fs: (() => string)[] = []; for (let i = 0; i < 2; i++) { const outer = i; for (let i = 10; i < 12; i++) { const inner = i; fs.push(() => outer + \":\" + inner); } } return J(fs.map(f => f())); }"));

    [Fact]
    public async Task SameNameLoopVariableCapturedOuterUncapturedInner() =>
        Assert.Equal("0,1", await Run("export function main(): string { const out: number[] = []; for (let i = 0; i < 2; i++) { const f = () => i; for (let i = 0; i < 3; i++) { } out.push(f()); } return J(out); }"));

    [Fact]
    public async Task ClosureCapturesShadowedNameCorrectly() =>
        Assert.Equal("1,2,1", await Run("export function main(): string { let x = 1; const a = () => x; { let x = 2; const b = () => x; return J([a(), b(), x - 1]); } }"));

    [Fact]
    public async Task ParameterShadowedByBlockLocal() =>
        Assert.Equal("9,3", await Run("function f(x: number): string { const out: number[] = []; { let x = 9; out.push(x); } out.push(x); return J(out); } export function main(): string { return f(3); }"));

    [Fact]
    public async Task CapturedParameterShadowedByBlockLocal() =>
        Assert.Equal("9,3,3", await Run("function f(x: number): string { const g = () => x; const out: number[] = []; { let x = 9; out.push(x); } out.push(x); out.push(g()); return J(out); } export function main(): string { return f(3); }"));

    [Fact]
    public async Task CatchParameterShadowsOuter() =>
        Assert.Equal("caught,outer", await Run("export function main(): string { const e = \"outer\"; const out: string[] = []; try { throw \"caught\"; } catch (e) { out.push(e as string); } out.push(e); return J(out); }"));

    [Fact]
    public async Task ClosureCapturesCatchParameter() =>
        Assert.Equal("boom,outer", await Run("export function main(): string { const e = \"outer\"; const fs: (() => string)[] = []; try { throw \"boom\"; } catch (e) { fs.push(() => e as string); } return J([fs[0](), e]); }"));

    [Fact]
    public async Task ShadowingInsideClosure() =>
        Assert.Equal("1,5,1", await Run("export function main(): string { let x = 1; const f = () => { const before = x; { let x = 5; return J([before, x, x - 4]); } }; return f(); }"));

    [Fact]
    public async Task ShadowingInsideAsyncFunction() =>
        Assert.Equal("5,0", await Run("async function f(): Promise<string> { let x = 0; const out: number[] = []; { let x = 5; await 1; out.push(x); } out.push(x); return J(out); } export async function main(): Promise<string> { return await f(); }"));

    [Fact]
    public async Task ShadowingInsideGenerator() =>
        Assert.Equal("5,0", await Run("function* g(): Generator<number> { let x = 0; { let x = 5; yield x; } yield x; } export function main(): string { const it = g(); const a = it.next().value as number; const b = it.next().value as number; return J([a, b]); }"));

    [Fact]
    public async Task ShadowedBoxedNamesInGeneratorSurviveYield() =>
        Assert.Equal("1,2,1", await Run("function* g(): Generator<() => number> { let x = 1; yield () => x; { let x = 2; yield () => x; } yield () => x; } export function main(): string { const it = g(); const a = (it.next().value as () => number)(); const b = (it.next().value as () => number)(); const c = (it.next().value as () => number)(); return J([a, b, c]); }"));
}
