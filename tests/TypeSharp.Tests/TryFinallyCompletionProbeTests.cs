using Xunit;

namespace TypeSharp.Tests;

/// <summary>RT-73 (3/5): return/break/continue out of try/catch/finally run the finally exactly once, in order, with the right value (probe corpus, expected values from JS semantics; checked against node).</summary>
public sealed class TryFinallyCompletionProbeTests
{
    public static IEnumerable<object[]> Cases() => new[]
    {
        new object[] { @"a01", @"1:10", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { n += 10 } }
export function main(): string { return f() + ':' + n; }
" },
        new object[] { @"a02", @"1", @"let log = '';
let n = 0;
function f(): number { let x = 1; try { return x } finally { x = 99 } }
export function main(): string { return String(f()); }
" },
        new object[] { @"a03", @"5eF", @"let log = '';
let n = 0;
function g(): number { log += 'e'; return 5 }
function f(): number { try { return g() } finally { log += 'F' } }
export function main(): string { const v = f(); return v + log; }
" },
        new object[] { @"a04", @"2", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { return 2 } }
export function main(): string { return String(f()); }
" },
        new object[] { @"a05", @"fin", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { throw new Error('fin') } }
export function main(): string { try { f(); } catch (e: any) { return e.message } return 'none'; }
" },
        new object[] { @"a06", @"cF", @"let log = '';
let n = 0;
function f(): string { try { throw new Error('x') } catch (e: any) { return 'c' } finally { log += 'F' } }
export function main(): string { const v = f(); return v + log; }
" },
        new object[] { @"a08", @"Fa", @"let log = '';
let n = 0;
export function main(): string { try { try { throw new Error('a') } finally { log += 'F' } } catch (e: any) { log += e.message } return log; }
" },
        new object[] { @"a09", @"1:12", @"let log = '';
let n = 0;
function f(): number { try { try { return 1 } finally { log += '1' } } finally { log += '2' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a10", @"2:o", @"let log = '';
let n = 0;
function f(): number { try { try { return 1 } finally { return 2 } } finally { log += 'o' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a11", @"3:i", @"let log = '';
let n = 0;
function f(): number { try { try { return 1 } finally { log += 'i' } } finally { return 3 } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a12", @"7", @"let log = '';
let n = 0;
function f(): number { try { throw new Error('x') } finally { return 7 } }
export function main(): string { return String(f()); }
" },
        new object[] { @"a13", @"3", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 5; i++) { try { if (i == 2) break; } finally { n++ } } return String(n); }
" },
        new object[] { @"a14", @"4:bb", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 4; i++) { try { if (i % 2 == 0) continue; log += 'b' } finally { n++ } } return n + ':' + log; }
" },
        new object[] { @"a15", @"abab", @"let log = '';
let n = 0;
export function main(): string { outer: for (let i = 0; i < 3; i++) { for (let j = 0; j < 3; j++) { try { try { if (j == 1) break outer; } finally { log += 'a' } } finally { log += 'b' } } } return log; }
" },
        new object[] { @"a16", @"abababababab", @"let log = '';
let n = 0;
export function main(): string { outer: for (let i = 0; i < 3; i++) { for (let j = 0; j < 3; j++) { try { try { if (j == 1) continue outer; } finally { log += 'a' } } finally { log += 'b' } } } return log; }
" },
        new object[] { @"a17", @"2", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 3; i++) { try { throw new Error('x') } catch (e: any) { if (i == 1) break; } finally { n++ } } return String(n); }
" },
        new object[] { @"a18", @"3:", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 3; i++) { try { throw new Error('x') } catch (e: any) { continue } finally { n++ } log += 'X' } return n + ':' + log; }
" },
        new object[] { @"a19", @"1", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 3; i++) { try { n += 1 } finally { break } } return String(n); }
" },
        new object[] { @"a20", @"3", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 3; i++) { try { n += 1 } finally { continue } } return String(n); }
" },
        new object[] { @"a21", @"2", @"let log = '';
let n = 0;
function f(): number { for (;;) { try { return 1 } finally { break } } return 2 }
export function main(): string { return String(f()); }
" },
        new object[] { @"a22", @"2", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 2; i++) { try { throw new Error('x') } finally { n++; continue } } return String(n); }
" },
        new object[] { @"a23", @"5", @"let log = '';
let n = 0;
function f(): number { for (;;) { try { break } finally { return 5 } } return 6 }
export function main(): string { return String(f()); }
" },
        new object[] { @"a24", @"FA", @"let log = '';
let n = 0;
export function main(): string { for (;;) { try { break } finally { log += 'F' } } log += 'A'; return log; }
" },
        new object[] { @"a25", @"outer", @"let log = '';
let n = 0;
export function main(): string { try { for (let i = 0; i < 1; i++) { try { break } catch (e: any) { log += 'inner' } } throw new Error('x') } catch (e: any) { log += 'outer' } return log; }
" },
        new object[] { @"a26", @"outer", @"let log = '';
let n = 0;
function f(): number { try { return 1 } catch (e: any) { return 2 } }
export function main(): string { try { f(); throw new Error('x') } catch (e: any) { log += 'outer' } return log; }
" },
        new object[] { @"a27", @"20000outer", @"let log = '';
let n = 0;
export function main(): string { let c = 0; try { for (let i = 0; i < 20000; i++) { try { c++; continue } finally { } } throw new Error('x') } catch (e: any) { log += 'outer' } return c + log; }
" },
        new object[] { @"a28", @"FA", @"let log = '';
let n = 0;
export function main(): string { switch (1) { case 1: try { break } finally { log += 'F' } case 2: log += 'no' } log += 'A'; return log; }
" },
        new object[] { @"a29", @"d.fd.", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 3; i++) { switch (i) { case 1: try { continue } finally { log += 'f' } default: log += 'd' } log += '.' } return log; }
" },
        new object[] { @"a30", @"3:4", @"let log = '';
let n = 0;
function f(): number { for (let i = 0; i < 5; i++) { try { if (i == 3) return i } finally { n++ } } return -1 }
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"a31", @"F", @"let log = '';
let n = 0;
function f(): void { try { return } finally { log += 'F' } }
export function main(): string { f(); return log; }
" },
        new object[] { @"a32", @"2", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { n++ } }
export function main(): string { f(); f(); return String(n); }
" },
        new object[] { @"a33", @"x:F", @"let log = '';
let n = 0;
function f(): string { try { throw new Error('x') } catch (e: any) { return e.message } finally { log += 'F' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a34", @"5:6", @"let log = '';
let n = 0;
function f(): number { let x = 0; try { x = 5; return x } finally { x = 6; log += x } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a35", @"1:ac", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { try { log += 'a'; throw new Error('z') } catch (e: any) { log += 'c' } } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a36", @"2:i", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { try { return 2 } finally { log += 'i' } } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a37", @"t", @"let log = '';
let n = 0;
export function main(): string { try { for (;;) { try { break } finally { throw new Error('t') } } } catch (e: any) { return e.message } return 'none'; }
" },
        new object[] { @"a38", @"b", @"let log = '';
let n = 0;
export function main(): string { try { try { throw new Error('a') } finally { throw new Error('b') } } catch (e: any) { return e.message } return 'none'; }
" },
        new object[] { @"a39", @"0:12", @"let log = '';
let n = 0;
function f(): number { let k = 1; try { return 0 } finally { const g = () => k; log += g(); k = 2; log += g() } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a40", @"0,1:ff", @"let log = '';
let n = 0;
export function main(): string { const fs: any[] = []; for (let i = 0; i < 3; i++) { try { fs.push(() => i); if (i == 1) break } finally { log += 'f' } } return fs.map((f: any) => f()).join(',') + ':' + log; }
" },
        new object[] { @"a41", @"1:10", @"let log = '';
let n = 0;
const f = (): number => { try { return 1 } finally { n += 10 } };
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"a42", @"1:5", @"let log = '';
let n = 0;
class C { n = 0; m(): number { try { return 1 } finally { this.n += 5 } } }
export function main(): string { const o = new C(); const v = o.m(); return v + ':' + o.n; }
" },
        new object[] { @"a43", @"2", @"let log = '';
let n = 0;
class C { v = 0; constructor() { try { this.v = 1; return } finally { this.v += 1 } } }
export function main(): string { return String(new C().v); }
" },
        new object[] { @"a44", @"1:1", @"let log = '';
let n = 0;
class C { get g(): number { try { return 1 } finally { n++ } } }
export function main(): string { const v = new C().g; return v + ':' + n; }
" },
        new object[] { @"a45", @"1:10", @"let log = '';
let n = 0;
async function f(): Promise<number> { try { return 1 } finally { n += 10 } }
export async function main(): Promise<string> { const v = await f(); return v + ':' + n; }
" },
        new object[] { @"a46", @"1:10", @"let log = '';
let n = 0;
async function f(): Promise<number> { try { return 1 } finally { await Promise.resolve(0); n += 10 } }
export async function main(): Promise<string> { const v = await f(); return v + ':' + n; }
" },
        new object[] { @"a47", @"2", @"let log = '';
let n = 0;
async function f(): Promise<void> { for (let i = 0; i < 3; i++) { try { await Promise.resolve(0); if (i == 1) break } finally { n++ } } }
export async function main(): Promise<string> { await f(); return String(n); }
" },
        new object[] { @"a48", @"outer", @"let log = '';
let n = 0;
async function f(): Promise<number> { try { return 1 } catch (e: any) { return 2 } }
export async function main(): Promise<string> { try { await f(); throw new Error('x') } catch (e: any) { log += 'outer' } return log; }
" },
        new object[] { @"a49", @"F5:true", @"let log = '';
let n = 0;
function* g(): any { try { yield 1; return 5 } finally { log += 'F' } }
export function main(): string { const it: any = g(); it.next(); const r = it.next(); log += String(r.value) + ':' + String(r.done); return log; }
" },
        new object[] { @"a50", @"0,1,9:ff", @"let log = '';
let n = 0;
function* g(): any { for (let i = 0; i < 3; i++) { try { yield i; if (i == 1) break } finally { log += 'f' } } yield 9 }
export function main(): string { const out: number[] = [...g()]; return out.join(',') + ':' + log; }
" },
        new object[] { @"a51", @"2", @"let log = '';
let n = 0;
for (let i = 0; i < 3; i++) { try { if (i == 1) break } finally { n++ } }
export function main(): string { return String(n); }
" },
        new object[] { @"a52", @"FA", @"let log = '';
let n = 0;
export function main(): string { blk: { try { break blk } finally { log += 'F' } log += 'no' } log += 'A'; return log; }
" },
        new object[] { @"a54", @"ffoffo", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 2; i++) { for (let j = 0; j < 3; j++) { try { if (j == 1) break } finally { log += 'f' } } log += 'o' } return log; }
" },
        new object[] { @"a55", @"0F", @"let log = '';
let n = 0;
export function main(): string { try { for (let i = 0; i < 3; i++) { if (i == 1) break; log += i } } finally { log += 'F' } return log; }
" },
        new object[] { @"a56", @"tf", @"let log = '';
let n = 0;
export function main(): string { try { log += 't' } catch (e: any) { log += 'c' } finally { log += 'f' } return log; }
" },
        new object[] { @"a57", @"tcf", @"let log = '';
let n = 0;
export function main(): string { try { log += 't'; throw new Error('x') } catch (e: any) { log += 'c' } finally { log += 'f' } return log; }
" },
        new object[] { @"a59", @"in:12", @"let log = '';
let n = 0;
function f(): string { try { throw new Error('x') } catch (e: any) { try { return 'in' } finally { log += '1' } } finally { log += '2' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a60", @"103", @"let log = '';
let n = 0;
export function main(): string { try { for (let i = 0; i < 3; i++) { try { continue } finally { n++ } } } finally { n += 100 } return String(n); }
" },
        new object[] { @"a61", @"1234", @"let log = '';
let n = 0;
export function main(): string { let i = 0; while (true) { try { i++; if (i > 3) break } finally { log += i } } return log; }
" },
        new object[] { @"a62", @"ffxf", @"let log = '';
let n = 0;
export function main(): string { let i = 0; do { try { i++; if (i < 3) continue; log += 'x' } finally { log += 'f' } } while (i < 3); return log; }
" },
        new object[] { @"a63", @"1fff", @"let log = '';
let n = 0;
export function main(): string { for (const v of [1, 2, 3]) { try { if (v == 2) continue; if (v == 3) break; log += v } finally { log += 'f' } } return log; }
" },
        new object[] { @"a64", @"a", @"let log = '';
let n = 0;
export function main(): string { const o = { a: 1, b: 2 }; for (const k in o) { try { break } finally { log += k } } return log; }
" },
        new object[] { @"a65", @"5:1", @"let log = '';
let n = 0;
function f(): number { for (const v of [5, 6]) { try { return v } finally { n++ } } return 0 }
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"a66", @"a:F", @"let log = '';
let n = 0;
function f(x: number): string { switch (x) { case 1: try { return 'a' } finally { log += 'F' } } return 'z' }
export function main(): string { const v = f(1); return v + ':' + log; }
" },
        new object[] { @"a68", @"t", @"let log = '';
let n = 0;
function f(): number { try { return 1 } catch (e: any) { log += 'bad' } finally { throw new Error('t') } }
export function main(): string { try { f() } catch (e: any) { log += e.message } return log; }
" },
        new object[] { @"a69", @"t", @"let log = '';
let n = 0;
function f(): number { try { throw new Error('q') } catch (e: any) { return 1 } finally { throw new Error('t') } }
export function main(): string { try { f() } catch (e: any) { log += e.message } return log; }
" },
        new object[] { @"a70", @"ok", @"let log = '';
let n = 0;
export function main(): string { for (;;) { try { throw new Error('x') } finally { break } } log += 'ok'; return log; }
" },
        new object[] { @"a72", @"2", @"let log = '';
let n = 0;
const o = { v: 1 };
function f(): any { try { return o } finally { o.v = 2 } }
export function main(): string { return String(f().v); }
" },
        new object[] { @"a73", @"b:1", @"let log = '';
let n = 0;
function f(a: boolean): string { try { return a ? 'a' : 'b' } finally { n++ } }
export function main(): string { const v = f(false); return v + ':' + n; }
" },
        new object[] { @"a75", @"1:abcd", @"let log = '';
let n = 0;
function f(): number { try { try { try { try { return 1 } finally { log += 'a' } } finally { log += 'b' } } finally { log += 'c' } } finally { log += 'd' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a76", @"10:11", @"let log = '';
let n = 0;
let cc = 0;
function f(k: number): number { try { if (k == 0) return 0; return 1 + f(k - 1) } finally { cc++ } }
export function main(): string { const v = f(10); return v + ':' + cc; }
" },
        new object[] { @"a77", @"f1ff3ff", @"let log = '';
let n = 0;
function f(): string { let r = ''; for (let i = 0; i < 6; i++) { try { if (i == 0) continue; if (i == 2) continue; if (i == 4) break; r += i } finally { r += 'f' } } return r }
export function main(): string { return f(); }
" },
        new object[] { @"a78", @"0ff2fR", @"let log = '';
let n = 0;
function f(): string { let r = ''; for (let i = 0; i < 8; i++) { try { if (i == 1) continue; if (i == 3) return r + 'R'; r += i } finally { r += 'f' } } return r }
export function main(): string { return f(); }
" },
        new object[] { @"a79", @"2,4,6:3", @"let log = '';
let n = 0;
export function main(): string { const r = [1, 2, 3].map((x: number) => { try { return x * 2 } finally { n++ } }); return r.join(',') + ':' + n; }
" },
        new object[] { @"a80", @"1ff3f", @"let log = '';
let n = 0;
export function main(): string { [1, 2, 3].forEach((v: number) => { try { if (v == 2) return; log += v } finally { log += 'f' } }); return log; }
" },
        new object[] { @"a81", @"5:1", @"let log = '';
let n = 0;
function f(): number { try { const g = (): number => { return 5 }; return g() } finally { n++ } }
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"a83", @"2", @"let log = '';
let n = 0;
export function main(): string { outer: for (let i = 0; i < 2; i++) { for (;;) { try { throw new Error('x') } finally { n++; continue outer } } } return String(n); }
" },
        new object[] { @"a85", @"outer", @"let log = '';
let n = 0;
export function main(): string { try { for (let i = 0; i < 3; i++) { try { throw new Error('x') } catch (e: any) { break } } throw new Error('y') } catch (e: any) { log += 'outer' } return log; }
" },
        new object[] { @"a87", @"1:1", @"let log = '';
let n = 0;
function f(): number { try { try { return 1 } finally { n++ } } catch (e: any) { n += 100 } return 0 }
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"a89", @"cA", @"let log = '';
let n = 0;
export function main(): string { for (;;) { try { break } finally { try { throw new Error('1') } catch (e: any) { log += 'c' } } } log += 'A'; return log; }
" },
        new object[] { @"a90", @"1:2", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { for (let i = 0; i < 5; i++) { if (i == 2) break; n++ } } }
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"a91", @"2", @"let log = '';
let n = 0;
export function main(): string { for (;;) { try { break } finally { for (let i = 0; i < 3; i++) { if (i == 1) continue; n += i } } } return String(n); }
" },
        new object[] { @"a92", @"1:io", @"let log = '';
let n = 0;
function f(): number { try { return 1 } finally { for (;;) { try { break } finally { log += 'i' } } log += 'o' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"a93", @"q1", @"let log = '';
let n = 0;
const fs: any[] = [];
function f(): number { try { throw new Error('q') } catch (e: any) { fs.push(() => e.message); return 1 } finally { n++ } }
export function main(): string { const v = f(); const g: any = fs[0]; return g() + v; }
" },
        new object[] { @"a94", @"1", @"let log = '';
let n = 0;
function f(): void { try { throw new Error('a') } finally { n++ } }
export function main(): string { try { f() } catch (e: any) { } return String(n); }
" },
        new object[] { @"a95", @"abc", @"let log = '';
let n = 0;
export function main(): string { try { switch (1) { case 1: log += 'a'; break; } log += 'b' } finally { log += 'c' } return log; }
" },
        new object[] { @"a97", @"5:1", @"let log = '';
let n = 0;
function f(): bigint { try { return 5n } finally { n++ } }
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"a99", @"false:1", @"let log = '';
let n = 0;
function f(): boolean { try { return false } finally { n++ } }
export function main(): string { const v = f(); return String(v) + ':' + n; }
" },
        new object[] { @"b01", @"caught", @"let log = '';
let n = 0;
export function main(): string { try { for (let k = 0; k < 50000; k++) { for (const v of [1]) { try { break } catch (e: any) { } } } throw new Error('x') } catch (e: any) { log += 'caught' } return log; }
" },
        new object[] { @"b04", @"c:F", @"let log = '';
let n = 0;
async function th(): Promise<number> { throw new Error('x') }
async function f(): Promise<string> { try { await th() } catch (e: any) { return 'c' } finally { log += 'F' } return 'no' }
export async function main(): Promise<string> { const v = await f(); return v + ':' + log; }
" },
        new object[] { @"b05", @"tFA", @"let log = '';
let n = 0;
export function main(): string { lbl: try { log += 't'; break lbl; } finally { log += 'F' } log += 'A'; return log; }
" },
        new object[] { @"b06", @"xF", @"let log = '';
let n = 0;
export function main(): string { try { blk: { break blk } log += 'x' } finally { log += 'F' } return log; }
" },
        new object[] { @"b07", @"2:oo", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 2; i++) { try { try { n++ } finally { continue } } finally { log += 'o' } } return n + ':' + log; }
" },
        new object[] { @"b08", @"r:o", @"let log = '';
let n = 0;
function f(): string { try { try { throw new Error('a') } finally { return 'r' } } finally { log += 'o' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"b10", @"x:aab", @"let log = '';
let n = 0;
function f(): string { for (let i = 0; i < 2; i++) { try { continue } finally { log += 'a' } } try { return 'x' } finally { log += 'b' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"b11", @"c:rc", @"let log = '';
let n = 0;
function f(): string { try { throw new Error('c') } catch (e: any) { try { throw new Error('d') } catch (e2: any) { return e.message } finally { log += 'r' } } finally { log += 'c' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"b12", @"3", @"let log = '';
let n = 0;
export function main(): string { let k = 0; while (k < 3) { try { k++; if (k < 3) continue } finally { n++ } } return String(n); }
" },
        new object[] { @"b13", @"pend", @"let log = '';
let n = 0;
export function main(): string { function f(): string { try { return 'pend' } finally { let z = 0; for (let i = 0; i < 3; i++) { z += i } log += z } }
 return f(); }
" },
        new object[] { @"b14", @"Fe", @"let log = '';
let n = 0;
export function main(): string { function f(): void { try { throw new Error('e') } finally { log += 'F' } }
 try { f() } catch (e: any) { log += e.message } return log; }
" },
        new object[] { @"b15", @"1:2", @"let log = '';
let n = 0;
function f(): number { let r = 0; try { r = 1; return r } finally { n = 2 } }
export function main(): string { const v = f(); return v + ':' + n; }
" },
        new object[] { @"b16", @"ab", @"let log = '';
let n = 0;
export function main(): string { function f(a: number): string { switch (a) { case 1: try { return 'a' } finally { log += 'x' } case 2: return 'b' } return 'c' }
 return f(1) + f(2); }
" },
        new object[] { @"b17", @"xx", @"let log = '';
let n = 0;
export function main(): string { function f(a: number): string { switch (a) { case 1: try { return 'a' } finally { log += 'x' } case 2: return 'b' } return 'c' }
 f(1); f(1); return log; }
" },
        new object[] { @"a98", @"null:1", @"let log = '';
let n = 0;
function f(): string | null { try { return null } finally { n++ } }
export function main(): string { const v = f(); return String(v) + ':' + n; }
" },
        new object[] { @"c01", @"1:1", @"let log = '';
let n = 0;
function* g(): any { const f = (): number => { try { return 1 } finally { n++ } }; yield f() }
export function main(): string { const a: number[] = [...g()]; return a[0] + ':' + n; }
" },
        new object[] { @"c05", @"933", @"let log = '';
let n = 0;
export function main(): string { let c = 0; for (let i = 0; i < 3; i++) { try { try { try { c++; continue } finally { n++ } } finally { n++ } } finally { n++ } } return String(n) + String(c) + String(n / 3); }
" },
        new object[] { @"c07", @"cz", @"let log = '';
let n = 0;
function f(): string { for (;;) { try { break } finally { try { throw new Error('x') } catch (e: any) { log += 'c' } } } return 'z' }
export function main(): string { const v = f(); return log + v + ''; }
" },
        new object[] { @"c08", @"fcftf.f", @"let log = '';
let n = 0;
export function main(): string { for (let i = 0; i < 4; i++) { try { if (i == 0) continue; if (i == 1) throw new Error('x'); if (i == 3) break; log += 't' } catch (e: any) { log += 'c'; continue } finally { log += 'f' } log += '.' } return log; }
" },
        new object[] { @"c10", @"true", @"let log = '';
let n = 0;
export function main(): string { const err = new Error('x'); try { try { throw err } finally { n++ } } catch (e: any) { return String(e === err) } return 'none'; }
" },
        new object[] { @"c11", @"51", @"let log = '';
let n = 0;
export function main(): string { try { try { throw 5 } finally { n++ } } catch (e: any) { return String(e) + n } return 'none'; }
" },
        new object[] { @"c13", @"c", @"let log = '';
let n = 0;
export function main(): string { for (;;) { try { throw new Error('x') } catch (e: any) { log += 'c' } finally { break } } return log; }
" },
        new object[] { @"c14", @"1:12345678", @"let log = '';
let n = 0;
function f(): number { try { try { try { try { try { try { try { try { return 1 } finally { log += '1' } } finally { log += '2' } } finally { log += '3' } } finally { log += '4' } } finally { log += '5' } } finally { log += '6' } } finally { log += '7' } } finally { log += '8' } }
export function main(): string { const v = f(); return v + ':' + log; }
" },
        new object[] { @"c15", @"3", @"let log = '';
let n = 0;
function f(): number { try { return 1 + 2 } finally { } }
export function main(): string { return String(f()); }
" },
        new object[] { @"c20", @"1:1", @"let log = '';
let n = 0;
const o = { m(): number { try { return 1 } finally { n++ } } };
export function main(): string { const v = o.m(); return v + ':' + n; }
" },
        new object[] { @"c21", @"6", @"let log = '';
let n = 0;
function f(k: number): number { try { if (k == 0) throw new Error('b'); return f(k - 1) } finally { n++ } }
export function main(): string { try { f(5) } catch (e: any) { } return String(n); }
" },
        new object[] { @"c22", @"io", @"let log = '';
let n = 0;
export function main(): string { for (;;) { try { throw new Error('x') } catch (e: any) { try { break } finally { log += 'i' } } finally { log += 'o' } } return log; }
" },
        new object[] { @"c27", @"4:b", @"let log = '';
let n = 0;
for (let i = 0; i < 4; i++) { try { if (i == 3) break; continue } finally { n++ } }
lbl: for (let i = 0; i < 2; i++) { for (;;) { try { continue lbl } finally { n += 0 } } }
export function main(): string { return n + ':b'; }
" },
        new object[] { @"c29", @"caught:F", @"let log = '';
let n = 0;
async function th(): Promise<number> { throw new Error('x') }
async function f(): Promise<string> { try { return await th() as any } catch (e: any) { return 'caught' } finally { log += 'F' } }
export async function main(): Promise<string> { const v = await f(); return v + ':' + log; }
" },
        new object[] { @"c30", @"3", @"let log = '';
let n = 0;
async function f(): Promise<void> { for (let i = 0; i < 3; i++) { try { continue } finally { await Promise.resolve(0); n++ } } }
export async function main(): Promise<string> { await f(); return String(n); }
" },
        new object[] { @"c31", @"a1b2", @"let log = '';
let n = 0;
class K { static s(): string { try { return 'a1' } finally { n++ } } }
export function main(): string { const v = K.s(); return v + 'b' + (n + 1); }
" },
        new object[] { @"c32", @"2:x", @"let log = '';
let n = 0;
function f(): string { try { return 'x' } finally { n++; n++ } }
export function main(): string { const v = f(); return n + ':' + v; }
" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task Probe(string name, string expected, string source) =>
        Assert.Equal(expected, await TryScript.Run(source));
}
