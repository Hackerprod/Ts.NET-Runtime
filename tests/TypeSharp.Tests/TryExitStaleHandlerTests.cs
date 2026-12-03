using Xunit;

namespace TypeSharp.Tests;

/// <summary>
/// RT-73 (2/5): a break/continue that leaves a try body must pop its handler (LeaveTry). Before, the EnterTry
/// handler stayed on the frame: a later unrelated throw in the same frame ran the wrong catch, and in a loop
/// the handler stack grew by one entry per iteration. Only try/catch (and an empty finally) are used here:
/// running the finally on such exits is the next commit.
/// </summary>
public sealed class TryExitStaleHandlerTests
{
    [Fact]
    public async Task LaterThrowIsCaughtByTheRightHandlerAfterBreak() =>
        Assert.Equal("outer:x", await TryScript.RunMain(
            "function f(): string { let r = ''; try { for (let i = 0; i < 1; i++) { try { break; } catch (e: any) { r += 'stale'; } } throw 'x'; } catch (e: any) { r += 'outer:' + e; } return r; }",
            "return f();"));

    [Fact]
    public async Task LaterThrowIsCaughtByTheRightHandlerAfterContinue() =>
        Assert.Equal("outer:x", await TryScript.RunMain(
            "function f(): string { let r = ''; try { for (let i = 0; i < 2; i++) { try { continue; } catch (e: any) { r += 'stale'; } } throw 'x'; } catch (e: any) { r += 'outer:' + e; } return r; }",
            "return f();"));

    [Fact]
    public async Task EmptyFinallyHandlerIsAlsoPopped() =>
        Assert.Equal("outer:x", await TryScript.RunMain(
            "function f(): string { let r = ''; try { for (let i = 0; i < 2; i++) { try { if (i == 0) continue; break; } finally { } } throw 'x'; } catch (e: any) { r += 'outer:' + e; } return r; }",
            "return f();"));

    // 100k continues/breaks: before, 100k stale handlers piled up and the next throw ran the wrong catch.
    [Fact]
    public async Task HundredThousandContinuesLeaveNoHandlerBehind() =>
        Assert.Equal("100000|outer:x", await TryScript.RunMain(
            "function f(): string { let c = 0; let r = ''; try { for (let i = 0; i < 100000; i++) { try { c++; continue; } catch (e: any) { r += 'stale'; } } throw 'x'; } catch (e: any) { r += 'outer:' + e; } return c + '|' + r; }",
            "return f();"));

    [Fact]
    public async Task HundredThousandBreaksLeaveNoHandlerBehind() =>
        Assert.Equal("100000|outer:x", await TryScript.RunMain(
            "function g(): number { for (;;) { try { break; } catch (e: any) { return -1; } } return 1; }\n" +
            "function f(): string { let c = 0; let r = ''; try { for (let i = 0; i < 100000; i++) { c += g(); } throw 'x'; } catch (e: any) { r += 'outer:' + e; } return c + '|' + r; }",
            "return f();"));

    [Fact]
    public async Task BreakOutOfThreeNestedTries() =>
        Assert.Equal("a|outer:x", await TryScript.RunMain(
            "function f(): string { let r = ''; try { for (;;) { try { try { try { r += 'a'; break; } catch (e: any) { r += '1'; } } catch (e: any) { r += '2'; } } catch (e: any) { r += '3'; } } r += '|'; throw 'x'; } catch (e: any) { r += 'outer:' + e; } return r; }",
            "return f();"));

    [Fact]
    public async Task LabelledBreakAndContinueAcrossSeveralTries() =>
        Assert.Equal("0.0,1.0,|outer:x", await TryScript.RunMain(
            "function f(): string { let r = ''; try { outer: for (let i = 0; i < 3; i++) { for (let j = 0; j < 3; j++) { try { try { if (j == 1) continue outer; if (i == 2) break outer; r += i + '.' + j + ','; } catch (e: any) { r += 'bad'; } } catch (e: any) { r += 'bad'; } } } r += '|'; throw 'x'; } catch (e: any) { r += 'outer:' + e; } return r; }",
            "return f();"));

    [Fact]
    public async Task BreakOutOfLabelledBlockAndSwitchInsideTry() =>
        Assert.Equal("ab|outer:x", await TryScript.RunMain(
            "function f(): string { let r = ''; try { blk: { try { r += 'a'; break blk; } catch (e: any) { r += 'bad'; } } switch (1) { case 1: try { r += 'b'; break; } catch (e: any) { r += 'bad'; } } r += '|'; throw 'x'; } catch (e: any) { r += 'outer:' + e; } return r; }",
            "return f();"));

    // break from a catch block: its own handler is already gone, the enclosing ones must stay balanced.
    [Fact]
    public async Task BreakAndContinueFromCatchBlocks() =>
        Assert.Equal("0,2,|outer:x", await TryScript.RunMain(
            "function f(): string { let r = ''; try { for (let i = 0; i < 4; i++) { try { try { throw 'y'; } catch (e: any) { if (i == 1) continue; if (i == 3) break; r += i + ','; } } catch (e: any) { r += 'bad'; } } r += '|'; throw 'x'; } catch (e: any) { r += 'outer:' + e; } return r; }",
            "return f();"));

    [Fact]
    public async Task InsideLambdaMethodAndModuleInit() =>
        Assert.Equal("l:ok|m:ok|k:ok", await TryScript.Run(
            "let ok0 = ''; for (let i = 0; i < 3; i++) { try { if (i == 0) continue; break; } catch (e: any) { ok0 = 'bad'; } } try { throw 'q'; } catch (e: any) { ok0 += 'ok'; }\n" +
            "class K { run(): string { let r = ''; for (let i = 0; i < 2; i++) { try { continue; } catch (e: any) { r += 'bad'; } } try { throw 'q'; } catch (e: any) { r += 'ok'; } return r; } }\n" +
            "export function main(): string { const lam = (): string => { let r = ''; for (let i = 0; i < 2; i++) { try { break; } catch (e: any) { r += 'bad'; } } try { throw 'q'; } catch (e: any) { r += 'ok'; } return r; };\n" +
            "return 'l:' + lam() + '|m:' + ok0 + '|k:' + new K().run(); }"));
}
