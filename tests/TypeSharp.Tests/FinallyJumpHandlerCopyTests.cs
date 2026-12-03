using Xunit;

namespace TypeSharp.Tests;

/// <summary>
/// RT-73 (1/5): the exception-path copy of a try/finally (no catch) used to run the finally body with the
/// thrown value still on the operand stack, so a return/break/continue inside the finally unbalanced it and
/// the scoped-stack verifier rejected the function (TS4001 "incompatible member-reference stack join").
/// </summary>
public sealed class FinallyJumpHandlerCopyTests
{
    // Each snippet calls a method on an array: that makes the function a member-reference (scoped) one.
    [Fact]
    public async Task ReturnInFinallyInsideCatchOfTryFinally() =>
        Assert.Equal("0", await TryScript.Run(
            "function f(): any { const arr: any[] = []; try { arr.push(1); } catch (e: any) { try { arr.push(2); } finally { return 7; } } finally { arr.push(3); } return 0; }\n" +
            "export function main(): string { return String(f()); }"));

    [Fact]
    public async Task ReturnInFinallyInsideCatchTaken() =>
        Assert.Equal("7", await TryScript.Run(
            "function f(): any { const arr: any[] = []; try { arr.push(1); throw 'a'; } catch (e: any) { try { arr.push(2); } finally { return 7; } } return 0; }\n" +
            "export function main(): string { return String(f()); }"));

    [Fact]
    public async Task BreakInFinallyWithoutCatch() =>
        Assert.Equal("0,1", await TryScript.Run(
            "export function main(): string { const arr: any[] = []; for (let i = 0; i < 3; i++) { try { arr.push(i); } finally { if (i == 1) break; } } return arr.join(','); }"));

    [Fact]
    public async Task ContinueInFinallyWithoutCatch() =>
        Assert.Equal("0,100,1,2,102", await TryScript.Run(
            "export function main(): string { const arr: any[] = []; for (let i = 0; i < 3; i++) { try { arr.push(i); } finally { if (i == 1) continue; arr.push(100 + i); } } return arr.join(','); }"));

    // The exception-path copy itself: the break/continue/return runs with a pending throw (it swallows it).
    [Fact]
    public async Task BreakInFinallySwallowsPendingThrow() =>
        Assert.Equal("0,1", await TryScript.Run(
            "export function main(): string { const arr: any[] = []; for (let i = 0; i < 3; i++) { try { arr.push(i); if (i == 1) throw 'x'; } finally { if (i == 1) break; } } return arr.join(','); }"));

    [Fact]
    public async Task ContinueInFinallySwallowsPendingThrow() =>
        Assert.Equal("0,1,2", await TryScript.Run(
            "export function main(): string { const arr: any[] = []; for (let i = 0; i < 3; i++) { try { arr.push(i); if (i == 1) throw 'x'; } finally { if (i == 1) continue; } } return arr.join(','); }"));

    [Fact]
    public async Task ReturnInFinallySwallowsPendingThrow() =>
        Assert.Equal("7|2", await TryScript.Run(
            "function f(arr: any[]): number { try { arr.push(1); throw 'x'; } finally { arr.push(2); return 7; } }\n" +
            "export function main(): string { const arr: any[] = []; const v = f(arr); return v + '|' + arr.length; }"));

    [Fact]
    public async Task LabelledBreakInFinallySwallowsPendingThrow() =>
        Assert.Equal("a0b0|0", await TryScript.Run(
            "export function main(): string { const arr: any[] = []; let k = 0; outer: for (let i = 0; i < 2; i++) { for (let j = 0; j < 2; j++) { try { arr.push('a' + i + 'b' + j); throw 'x'; } finally { break outer; } } } return arr.join(',') + '|' + k; }"));

    // A throw that is not swallowed still propagates after the finally (the spill reloads it).
    [Fact]
    public async Task PendingThrowStillRethrownWhenFinallyHasConditionalExit() =>
        Assert.Equal("caught x|1,2", await TryScript.Run(
            "export function main(): string { const arr: any[] = []; try { for (let i = 0; i < 3; i++) { try { arr.push(1); throw 'x'; } finally { arr.push(2); if (i == 5) break; } } } catch (e: any) { return 'caught ' + e + '|' + arr.join(','); } return 'none'; }"));

    [Fact]
    public void ExitFreeFinallyBytesAreUnchanged()
    {
        // Pinned against the pre-RT-73 compiler (ec89da9): no jump out of the finally, so no spill.
        Assert.Equal("86EF77B286F17262", TryScript.Hash("export function main(): string { let s = ''; try { s += 'a'; } finally { s += 'f'; } return s; }"));
        // An inner loop with its own break is not a jump out of the finally.
        Assert.Equal("3AA88AA59B9BB9F3", TryScript.Hash("export function main(): string { let s = ''; try { s += 'a'; } finally { for (let i = 0; i < 2; i++) { if (i == 1) break; s += 'f'; } } return s; }"));
    }
}
