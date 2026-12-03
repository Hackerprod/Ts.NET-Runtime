using Xunit;

namespace TypeSharp.Tests;

/// <summary>
/// RT-73 (3/5): return/break/continue out of try/finally run the finally exactly once, with the pending completion
/// kept, overridden or replaced exactly as JavaScript does. Expected values come from node (same source, types stripped).
/// </summary>
public sealed class TryFinallyCompletionTests
{
    [Fact]
    public async Task ReturnRunsFinallyAndKeepsTheValue() =>
        Assert.Equal("5eF", await TryScript.RunMain("function g(): number { log += 'e'; return 5; }\nfunction f(): number { try { return g(); } finally { log += 'F'; } }",
            "const v = f(); return v + log;"));

    [Fact]
    public async Task ReturnValueIsFixedBeforeTheFinally() =>
        Assert.Equal("1", await TryScript.RunMain("function f(): number { let x = 1; try { return x; } finally { x = 99; } }",
            "return String(f());"));

    [Fact]
    public async Task FinallyReturnOverridesReturn() =>
        Assert.Equal("2", await TryScript.RunMain("function f(): number { try { return 1; } finally { return 2; } }",
            "return String(f());"));

    [Fact]
    public async Task FinallyReturnOverridesThrow() =>
        Assert.Equal("3", await TryScript.RunMain("function f(): number { try { throw new Error('x'); } finally { return 3; } }",
            "return String(f());"));

    [Fact]
    public async Task FinallyThrowReplacesReturn() =>
        Assert.Equal("fin", await TryScript.RunMain("function f(): number { try { return 1; } finally { throw new Error('fin'); } }",
            "try { f(); } catch (e: any) { return e.message; } return 'none';"));

    [Fact]
    public async Task FinallyBreakOverridesReturn() =>
        Assert.Equal("b", await TryScript.RunMain("function f(): string { for (;;) { try { return 'r'; } finally { break; } } return 'b'; }",
            "return f();"));

    [Fact]
    public async Task FinallyContinueOverridesBreak() =>
        Assert.Equal("012", await TryScript.RunMain("function f(): string { let r = ''; for (let i = 0; i < 3; i++) { try { break; } finally { r += i; continue; } } return r; }",
            "return f();"));

    [Fact]
    public async Task ChainedFinallysRunInnerToOuter() =>
        Assert.Equal("1:12", await TryScript.RunMain("function f(): number { try { try { return 1; } finally { log += '1'; } } finally { log += '2'; } }",
            "const v = f(); return v + ':' + log;"));

    [Fact]
    public async Task EightNestedFinallysOnReturn() =>
        Assert.Equal("1:12345678", await TryScript.RunMain("function f(): number { try { try { try { try { try { try { try { try { return 1; } finally { log += '1'; } } finally { log += '2'; } } finally { log += '3'; } } finally { log += '4'; } } finally { log += '5'; } } finally { log += '6'; } } finally { log += '7'; } } finally { log += '8'; } }",
            "const v = f(); return v + ':' + log;"));

    [Fact]
    public async Task EightNestedFinallysOnContinue() =>
        Assert.Equal("3:24", await TryScript.RunMain("function f(): string { let c = 0; for (let i = 0; i < 3; i++) { try { try { try { try { try { try { try { try { c++; continue; } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } return c + ':' + n; }",
            "return f();"));

    [Fact]
    public async Task LabelledContinueRunsEveryFinallyOnTheWay() =>
        Assert.Equal("j0i0j0i1", await TryScript.RunMain("function f(): string { outer: for (let i = 0; i < 2; i++) { try { for (let j = 0; j < 2; j++) { try { if (j == 0) continue outer; } finally { log += 'j' + j; } } } finally { log += 'i' + i; } } return log; }",
            "return f();"));

    [Fact]
    public async Task LabelledBreakRunsEveryFinallyOnTheWay() =>
        Assert.Equal("aj0j1i0", await TryScript.RunMain("function f(): string { outer: for (let i = 0; i < 3; i++) { try { for (let j = 0; j < 3; j++) { try { if (j == 1) break outer; log += 'a'; } finally { log += 'j' + j; } } } finally { log += 'i' + i; } } return log; }",
            "return f();"));

    [Fact]
    public async Task LabelledBlockBreakRunsFinally() =>
        Assert.Equal("F", await TryScript.RunMain("function f(): string { blk: { try { break blk; } finally { log += 'F'; } } return log; }",
            "return f();"));

    [Fact]
    public async Task SwitchBreakInsideTryRunsFinally() =>
        Assert.Equal("F", await TryScript.RunMain("function f(a: number): string { switch (a) { case 1: try { break; } finally { log += 'F'; } log += 'no'; case 2: log += 'two'; } return log; }",
            "return f(1);"));

    [Fact]
    public async Task ReturnFromSwitchInsideTry() =>
        Assert.Equal("abxx", await TryScript.RunMain("function f(a: number): string { try { switch (a) { case 1: return 'a'; default: return 'b'; } } finally { log += 'x'; } }",
            "return f(1) + f(2) + log;"));

    [Fact]
    public async Task ReturnInCatchRunsFinally() =>
        Assert.Equal("cF", await TryScript.RunMain("function f(): string { try { throw new Error('x'); } catch (e: any) { return 'c'; } finally { log += 'F'; } }",
            "const v = f(); return v + log;"));

    [Fact]
    public async Task BreakInCatchRunsFinally() =>
        Assert.Equal("F", await TryScript.RunMain("function f(): string { for (;;) { try { throw new Error('x'); } catch (e: any) { break; } finally { log += 'F'; } } return log; }",
            "return f();"));

    [Fact]
    public async Task ContinueInTryAndCatchRunsFinallyEveryIteration() =>
        Assert.Equal("f0cf1tf2f3", await TryScript.RunMain("function f(): string { for (let i = 0; i < 4; i++) { try { if (i == 0) continue; if (i == 1) throw new Error('x'); if (i == 3) break; log += 't'; } catch (e: any) { log += 'c'; continue; } finally { log += 'f' + i; } } return log; }",
            "return f();"));

    [Fact]
    public async Task FinallyWithItsOwnLoopAndBreak() =>
        Assert.Equal("pend3", await TryScript.RunMain("function f(): string { try { return 'pend'; } finally { let z = 0; for (let i = 0; i < 5; i++) { if (i == 3) break; z += i; } log += z; } }",
            "const v = f(); return v + log;"));

    [Fact]
    public async Task FinallyWithItsOwnContinueDoesNotLeaveTheLoop() =>
        Assert.Equal("k0k2k0k2", await TryScript.RunMain("function f(): string { for (let i = 0; i < 2; i++) { try { continue; } finally { for (let k = 0; k < 3; k++) { if (k == 1) continue; log += 'k' + k; } } } return log; }",
            "return f();"));

    [Fact]
    public async Task ExitInFinallyOfInnerTryGoesThroughOuterFinally() =>
        Assert.Equal("r:o", await TryScript.RunMain("function f(): string { try { try { throw new Error('a'); } finally { return 'r'; } } finally { log += 'o'; } }",
            "const v = f(); return v + ':' + log;"));

    [Fact]
    public async Task FinallyRunsExactlyOnce() =>
        Assert.Equal("2", await TryScript.RunMain("function f(): number { try { return 1; } finally { n++; } }",
            "f(); f(); return String(n);"));

    [Fact]
    public async Task NoStaleHandlerAfterReturnInsideLoop() =>
        Assert.Equal("50000:100000:x", await TryScript.RunMain("function g(i: number): number { try { return i; } finally { n++; } }\nfunction f(): string { let s = 0; try { for (let i = 0; i < 100000; i++) { s += g(i) & 1; } throw 'x'; } catch (e: any) { return s + ':' + n + ':' + e; } }",
            "return f();"));

    [Fact]
    public async Task HundredThousandContinuesWithFinally() =>
        Assert.Equal("100000:100000:x", await TryScript.RunMain("function f(): string { let c = 0; try { for (let i = 0; i < 100000; i++) { try { c++; continue; } finally { n++; } } throw 'x'; } catch (e: any) { return c + ':' + n + ':' + e; } }",
            "return f();"));

    [Fact]
    public async Task ReturnVoidRunsFinally() =>
        Assert.Equal("F", await TryScript.RunMain("function f(): void { try { return; } finally { log += 'F'; } }",
            "f(); return log;"));

    [Fact]
    public async Task ReturnObjectAndBigInt() =>
        Assert.Equal("15FG", await TryScript.RunMain("function f(): any { try { return { a: 1 }; } finally { log += 'F'; } }\nfunction h(): bigint { try { return 5n; } finally { log += 'G'; } }",
            "const o = f(); return o.a + String(h()) + log;"));

    [Fact]
    public async Task LambdaClassMemberAndAccessorsAreIndependentOfOuterTries() =>
        Assert.Equal("mgsl:kdabce", await TryScript.RunMain("class K { m(): string { try { return 'm'; } finally { log += 'a'; } } get g(): string { try { return 'g'; } finally { log += 'b'; } } static s(): string { try { return 's'; } finally { log += 'c'; } } constructor() { try { log += 'k'; return; } finally { log += 'd'; } } }",
            "const k = new K(); const lam = (): string => { try { return 'l'; } finally { log += 'e'; } }; return k.m() + k.g + K.s() + lam() + ':' + log;"));

    [Fact]
    public async Task ReturnInsideLambdaDoesNotCrossTheOuterTry() =>
        Assert.Equal("inxF", await TryScript.RunMain("function f(): string { try { const lam = (): string => { return 'in'; }; return lam() + 'x'; } finally { log += 'F'; } }",
            "const v = f(); return v + log;"));

    [Fact]
    public async Task ObjectLiteralMethodAndArrowInTry() =>
        Assert.Equal("1:1", await TryScript.RunMain("const o = { m(): number { try { return 1; } finally { n++; } } };",
            "const v = o.m(); return v + ':' + n;"));

    [Fact]
    public async Task RecursionWithFinally() =>
        Assert.Equal("6", await TryScript.RunMain("function f(k: number): number { try { if (k == 0) throw new Error('b'); return f(k - 1); } finally { n++; } }",
            "try { f(5); } catch (e: any) { } return String(n);"));

    [Fact]
    public async Task ThrowInFinallyReplacesPendingBreak() =>
        Assert.Equal("fin", await TryScript.RunMain("function f(): string { for (;;) { try { break; } finally { throw new Error('fin'); } } }",
            "try { f(); } catch (e: any) { return e.message; } return 'none';"));

    [Fact]
    public async Task RethrownExceptionKeepsItsIdentity() =>
        Assert.Equal("true1", await TryScript.RunMain("",
            "const err = new Error('x'); try { try { throw err; } finally { n++; } } catch (e: any) { return String(e === err) + n; } return 'none';"));

    [Fact]
    public async Task TryFinallyWithoutExitStillRethrows() =>
        Assert.Equal("Fe", await TryScript.RunMain("function f(): void { try { throw new Error('e'); } finally { log += 'F'; } }",
            "try { f(); } catch (e: any) { log += e.message; } return log;"));

    [Fact]
    public async Task VerifierFinallyReturnInLegacyAndCompletionShapes() =>
        Assert.Equal("1,2,1", await TryScript.RunMain("function a(): any { const arr: any[] = []; try { arr.push(1); } finally { return arr.length; } }\nfunction b(): any { const arr: any[] = []; try { arr.push(1); return 9; } finally { arr.push(2); return arr.length; } }\nfunction c(): any { const arr: any[] = []; try { arr.push(1); } catch (e: any) { arr.push(2); } finally { return arr.length; } }",
            "return a() + ',' + b() + ',' + c();"));

    [Fact]
    public async Task VerifierFinallyBreakAndContinueInNestedCatch() =>
        Assert.Equal("t0,f0,t1,c1,f1,t2,c2,f2", await TryScript.RunMain("function f(): string { const arr: any[] = []; for (let i = 0; i < 4; i++) { try { try { arr.push('t' + i); if (i == 1 || i == 2) throw 'x'; } catch (e: any) { try { arr.push('c' + i); } finally { if (i == 1) continue; if (i == 2) break; } } } finally { arr.push('f' + i); } } return arr.join(','); }",
            "return f();"));

    [Fact]
    public async Task ReturnInFinallyInsideCatchOfTryFinallyRunsTheOuterFinally() =>
        Assert.Equal("7|1,2,3", await TryScript.RunMain("function f(arr: any[]): any { try { arr.push(1); throw 'a'; } catch (e: any) { try { arr.push(2); } finally { return 7; } } finally { arr.push(3); } return 0; }",
            "const arr: any[] = []; const v = f(arr); return v + '|' + arr.join(',');"));

    [Fact]
    public async Task AsyncAwaitInTryFinallyWithReturn() =>
        Assert.Equal("r:F", await TryScript.Run("let log = ''; let n = 0;\nasync function f(): Promise<string> { try { await Promise.resolve(1); return 'r'; } finally { await Promise.resolve(2); log += 'F'; } }\nexport async function main(): Promise<string> { const v = await f(); return v + ':' + log; }"));

    [Fact]
    public async Task AsyncFinallyContinueAfterAwait() =>
        Assert.Equal("3", await TryScript.Run("let log = ''; let n = 0;\nasync function f(): Promise<void> { for (let i = 0; i < 3; i++) { try { continue; } finally { await Promise.resolve(0); n++; } } }\nexport async function main(): Promise<string> { await f(); return String(n); }"));

    [Fact]
    public async Task AsyncReturnInsideCatchAfterAwaitedRejection() =>
        Assert.Equal("caught:F", await TryScript.Run("let log = ''; let n = 0;\nasync function th(): Promise<number> { throw new Error('x'); }\nasync function f(): Promise<string> { try { return String(await th()); } catch (e: any) { return 'caught'; } finally { log += 'F'; } }\nexport async function main(): Promise<string> { const v = await f(); return v + ':' + log; }"));

    [Fact]
    public async Task GeneratorsKeepTheirRegionMechanism() =>
        Assert.Equal("1,2|0,2|Ff0f1f2", await TryScript.RunMain("function* g(): any { try { yield 1; yield 2; } finally { log += 'F'; } }\nfunction* h(): any { for (let i = 0; i < 3; i++) { try { if (i == 1) continue; yield i; } finally { log += 'f' + i; } } }",
            "const a: any[] = Array.from(g()); const b: any[] = Array.from(h()); return a.join(',') + '|' + b.join(',') + '|' + log;"));

    [Fact]
    public async Task ModuleTopLevelLoopWithFinally() =>
        Assert.Equal("f0f1c", await TryScript.RunMain("let ok0 = ''; for (let i = 0; i < 3; i++) { try { if (i == 0) continue; break; } finally { ok0 += 'f' + i; } }\ntry { throw 'q'; } catch (e: any) { ok0 += 'c'; }",
            "return ok0;"));

}
