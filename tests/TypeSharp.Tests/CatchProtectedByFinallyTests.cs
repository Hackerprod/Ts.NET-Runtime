using Xunit;

namespace TypeSharp.Tests;

/// <summary>
/// RT-73 (4/5): the catch block of a try/catch/finally is protected by the finally handler, so a throw inside
/// catch still runs the finally (before, the catch handler was already popped and the finally was skipped).
/// Expected values come from node (same source, types stripped).
/// </summary>
public sealed class CatchProtectedByFinallyTests
{
    [Fact]
    public async Task ThrowInCatchRunsFinally() =>
        Assert.Equal("Fb", await TryScript.RunMain("function f(): void { try { throw new Error('a'); } catch (e: any) { throw new Error('b'); } finally { log += 'F'; } }",
            "try { f(); } catch (e: any) { log += e.message; } return log;"));

    [Fact]
    public async Task FinallyReturnSwallowsAThrowFromCatch() =>
        Assert.Equal("swallowed", await TryScript.RunMain("function f(): string { try { throw new Error('a'); } catch (e: any) { throw new Error('b'); } finally { return 'swallowed'; } }",
            "return f();"));

    [Fact]
    public async Task ThrowInCatchRunsEveryEnclosingFinallyInOrder() =>
        Assert.Equal("1b2", await TryScript.RunMain("function f(): void { try { try { throw 'a'; } catch (e: any) { throw 'b'; } finally { log += '1'; } } catch (e: any) { log += e; } finally { log += '2'; } }",
            "f(); return log;"));

    [Fact]
    public async Task ThrowInCatchWithFinallyInsideLoop() =>
        Assert.Equal("c0f0f1b1c2f2", await TryScript.RunMain("function f(): string { for (let i = 0; i < 3; i++) { try { try { throw 'a'; } catch (e: any) { if (i == 1) throw 'b' + i; log += 'c' + i; } finally { log += 'f' + i; } } catch (e: any) { log += e; } } return log; }",
            "return f();"));

    [Fact]
    public async Task CatchWithCapturedVariableAndThrowRunsFinally() =>
        Assert.Equal("aFb", await TryScript.RunMain("function f(): string { try { throw 'a'; } catch (e: any) { const g = () => e; log += g(); throw 'b'; } finally { log += 'F'; } }",
            "try { f(); } catch (e: any) { log += e; } return log;"));

    [Fact]
    public async Task ExceptionFromCatchIsNotCaughtByTheSameCatch() =>
        Assert.Equal("cFb", await TryScript.RunMain("function f(): string { try { throw 'a'; } catch (e: any) { log += 'c'; throw 'b'; } finally { log += 'F'; } }",
            "try { f(); } catch (e: any) { log += e; } return log;"));

    [Fact]
    public async Task NormalCompletionOfCatchFinallyStillContinues() =>
        Assert.Equal("cF!", await TryScript.RunMain("function f(): string { try { throw 'a'; } catch (e: any) { log += 'c'; } finally { log += 'F'; } return log + '!'; }",
            "return f();"));

    [Fact]
    public async Task NoThrowSkipsTheCatchButRunsTheFinally() =>
        Assert.Equal("tF", await TryScript.RunMain("function f(): string { try { log += 't'; } catch (e: any) { log += 'c'; } finally { log += 'F'; } return log; }",
            "return f();"));

    [Fact]
    public async Task ThrowInTryRethrownByCatchThenFinallyThenOuterCatch() =>
        Assert.Equal("Far", await TryScript.RunMain("function f(): void { try { throw 'a'; } catch (e: any) { throw e + 'r'; } finally { log += 'F'; } }",
            "try { f(); } catch (e: any) { return log + e; } return 'none';"));

    [Fact]
    public async Task BreakInCatchAfterThrowInCatchHandlerCountsAreBalanced() =>
        Assert.Equal("f0f1z", await TryScript.RunMain("function f(): string { for (let i = 0; i < 3; i++) { try { try { throw 'a'; } catch (e: any) { if (i == 1) break; } finally { log += 'f' + i; } } catch (e: any) { log += 'bad'; } } try { throw 'z'; } catch (e: any) { log += e; } return log; }",
            "return f();"));

    [Fact]
    public async Task AsyncThrowInCatchRunsFinally() =>
        Assert.Equal("b:F", await TryScript.Run("let log = ''; let n = 0;\nasync function th(): Promise<number> { throw new Error('x'); }\nasync function f(): Promise<string> { try { await th(); return 'no'; } catch (e: any) { await Promise.resolve(0); throw new Error('b'); } finally { log += 'F'; } }\nexport async function main(): Promise<string> { try { await f(); } catch (e: any) { return e.message + ':' + log; } return 'none'; }"));

}
