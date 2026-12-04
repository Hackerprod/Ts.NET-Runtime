using Xunit;

namespace TypeSharp.Tests;

/// <summary>
/// RT-73: code that has no try/finally exit to lower must keep exactly the bytes the compiler produced before
/// (fingerprints taken at ec89da9, the commit before RT-73): try-free code, try/catch with returns, exit-free
/// try/finally and generators. A pinned fingerprint changing means the lowering reached code it must not touch.
/// </summary>
public sealed class TryBytecodeShapeTests
{
    [Theory]
    // try-free control flow: loops, switch, labelled break/continue, returns
    [InlineData("export function main(): string { let s = 0; outer: for (let i = 0; i < 5; i++) { for (let j = 0; j < 5; j++) { if (j == 2) continue outer; if (i == 3) break outer; s += j; } } switch (s) { case 1: s++; break; default: s--; } return String(s); }", "4ED8DEBF233EFE8C")]
    // try/catch: return in the try body, in the catch block, and fall-through
    [InlineData("function f(x: number): number { try { if (x > 1) return 1; } catch (e: any) { return 2; } return 3; }\nexport function main(): string { return String(f(2)); }", "1314B0B75B6D0A02")]
    [InlineData("function f(x: number): number { try { if (x > 1) throw 'a'; return 0; } catch (e: any) { if (x > 5) return 2; } return 3; }\nexport function main(): string { return String(f(2)); }", "81203C3F388D6F3E")]
    // async method with a catch-only try and returns (the shape SKYNET GC uses); RT-97 added the method
    // mark and the class table to this one
    [InlineData("class C { async m(x: number): Promise<number> { try { const v = await Promise.resolve(x); return v; } catch (e: any) { return -1; } } }\nexport async function main(): Promise<string> { return String(await new C().m(1)); }", "9EF0CB1622F2188C")]
    // generator with try/finally keeps its region mechanism
    [InlineData("function* g(): any { try { yield 1; yield 2; } finally { yield 3; } }\nexport function main(): string { const a: any[] = Array.from(g()); return a.join(','); }", "F8807E91A9CDEF6F")]
    public void ExitFreeCodeKeepsItsBytes(string source, string pin) => Assert.Equal(pin, TryScript.Hash(source));

    // Size of the generated code (all functions, bytes). The completion shape emits the finally once and adds a
    // short dispatch per distinct exit. Before RT-73 these two programs were 96 and 523 bytes (with the wrong
    // semantics: the finally never ran on return): +71 bytes for one try/finally, about +122% for eight nested.
    [Theory]
    [InlineData("let n = 0;\nfunction f(): number { try { return 1; } finally { n++; } }\nexport function main(): string { return String(f()); }", 167)]
    [InlineData("let n = 0;\nfunction f(): number { try { try { try { try { try { try { try { try { return 1; } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } } finally { n++; } }\nexport function main(): string { return String(f()); }", 1161)]
    public void CompletionShapeCodeSize(string source, int size) => Assert.Equal(size, TryScript.CodeSize(source));

    private const string ExitFreeTryCatchFinally =
        "export function main(): string { let s = ''; try { s += 'a'; } catch (e: any) { s += 'c'; } finally { s += 'f'; } return s; }";

    // RT-73 (4/5) is the one change that reaches exit-free code: the catch block gets its own handler. At ec89da9
    // this program hashed 8DB21CEA0652B21F and took 96 bytes; it now takes 170 (+74). Reverting that commit
    // restores the old bytes; nothing else in the lowering depends on them.
    [Fact]
    public void ExitFreeTryCatchFinallyHasTheProtectedCatchShape()
    {
        Assert.NotEqual("8DB21CEA0652B21F", TryScript.Hash(ExitFreeTryCatchFinally));
        Assert.Equal(170, TryScript.CodeSize(ExitFreeTryCatchFinally));
    }
}
