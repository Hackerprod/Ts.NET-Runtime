using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.Interop.HostExports;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-16: int64 (and therefore every integer literal outside the int32 range) is assignable to `number`,
// because int64 is a number-class carrier (GC-04). uint64 and bigint never widen to `number`.
// Each row is `id @@ declarations @@ expression @@ expected`; the generated export is
// `export function t(): any { const r: any = (<expression>); return typeof r + ":" + String(r); }`.
public sealed class LongHost { [TsExport("hostLong")] public long HostLong() => 1781918434515L; }

public sealed class NumberLiteralAssignabilityTests
{
    private const string Cells = """
P1 @@ function f(x: number): number { return x; } @@ f(1781918434515) @@ number:1781918434515
P1b @@ function f(x: number): number { return x; } @@ f(1781918434515) === 1781918434515.0 @@ boolean:true
P2 @@ function f(): number { return 1781918434515; } @@ f() @@ number:1781918434515
P3 @@ class C { v: number = 1781918434515; } @@ new C().v @@ number:1781918434515
P3b @@ class C { v: number = 0; } @@ (() => { const c = new C(); c.v = 1781918434515; return c.v; })() @@ number:1781918434515
P4 @@ - @@ (() => { const m = new Map<number, string>(); m.set(1781918434515, "a"); return m.get(1781918434515); })() @@ string:a
P4b @@ - @@ (() => { const m = new Map<number, string>(); return m.get(1781918434515) === undefined; })() @@ boolean:true
P4c @@ - @@ (() => { const s = new Set<number>(); s.add(1781918434515); return s.has(1781918434515); })() @@ boolean:true
P5 @@ - @@ (() => { const a: number[] = [1, 2]; return a[1781918434515] === undefined; })() @@ boolean:true
P6 @@ - @@ (() => { const o: { n: number } = { n: 1781918434515 }; return o.n; })() @@ number:1781918434515
P7 @@ function f(x: number = 1781918434515): number { return x; } @@ f() + ":" + f(2) @@ string:1781918434515:2
P8 @@ function f(x: number): number { return x; } @@ f(-1781918434515) @@ number:-1781918434515
P9 @@ function f(x: number): number { return x; } @@ f(0x1FFFFFFFFF) @@ number:137438953471
P10 @@ function f(x: number): number { return x; } @@ f(1_000_000_000_000) @@ number:1000000000000
P11 @@ - @@ 1781918434515 as number @@ number:1781918434515
P12 @@ function f(x: number): number { return x; } @@ f(1) + 1781918434515 + ":" + f(1781918434515) / 2 @@ string:1781918434516:890959217257.5
P13 @@ function f(x: number): number { return x; } @@ f(5) < 1781918434515 && f(1781918434515) >= 1781918434515 @@ boolean:true
P14 @@ function sw(x: number): string { switch (x) { case 1781918434515: return "hit"; default: return "miss"; } } @@ sw(1781918434515) + sw(1781918434516) @@ string:hitmiss
P15 @@ function f(x: number): number { return x; } @@ `v=${f(1781918434515)}` @@ string:v=1781918434515
P16 @@ function f(x: number): number { return x; } @@ JSON.stringify({ a: f(1781918434515) }) @@ string:{"a":1781918434515}
P17 @@ - @@ (() => { const n: number | null = 1781918434515; const u: number | string = 1781918434515; return String(n) + String(u); })() @@ string:17819184345151781918434515
P18 @@ async function a(): Promise<number> { return 1781918434515; } @@ a() @@ object:[object Promise]
P19 @@ function id<T>(x: T): T { return x; } @@ id<number>(1781918434515) + ((x: number) => x)(1781918434515) @@ number:3563836869030
P20 @@ - @@ (() => { const x: number[] = [1781918434515, 1]; return x[0] + x[1]; })() @@ number:1781918434516
P21 @@ - @@ (() => { const o: Record<string, number> = { k: 1781918434515 }; return o.k; })() @@ number:1781918434515
B1 @@ function f(x: number): number { return x; } @@ f(5i64) + ":" + f(5000000000i64) @@ string:5:5000000000
N3 @@ function f(x: number): number { return x; } @@ f(9007199254740992) @@ number:9007199254740992
N3b @@ function f(x: number): number { return x; } @@ f(9007199254740994) @@ number:9007199254740994
N4 @@ function f(x: number): number { return x; } @@ f(9007199254740993) === 9007199254740993 @@ boolean:true
N5 @@ function f(x: number): number { return x; } @@ f(76561198000000000) @@ number:76561198000000000
N6 @@ function f(x: number): number { return x; } @@ f(9223372036854775807) @@ number:9223372036854775807
R2 @@ function f(x: int64): int64 { return x; } @@ f(1781918434515) + ":" + f(9007199254740993) @@ string:1781918434515:9007199254740993
R4 @@ function f(x: number): number { return x; } @@ (() => { const i: int32 = 5; const m = new Map<number, string>(); m.set(5, "k"); return f(5) + f(i) + m.size; })() @@ number:11
R5 @@ function f(x: number): number { return x; } @@ f(1e12) + ":" + f(1781918434515.0) @@ string:1000000000000:1781918434515
V1 @@ function f(x: number): number { return x; } @@ (() => { const a: int64 = 1781918434515; return f(a); })() @@ number:1781918434515
V2 @@ - @@ (() => { const a: int64 = 7; const n: number = a; return n / 2; })() @@ number:3.5
V3 @@ - @@ (() => { const a: int64 = 5; let n: number = 2; n = a; return n / 2; })() @@ number:2.5
V4 @@ class C { v: number = 0; } @@ (() => { const c = new C(); const a: int64 = 1781918434515; c.v = a; return c.v / 2; })() @@ number:890959217257.5
V5 @@ function id<T>(x: T): T { return x; } @@ (() => { const a: int64 = 1781918434515; const r: number = id(a); return r / 2; })() @@ number:890959217257.5
V6 @@ function id<T>(x: T): T { return x; } @@ (() => { const a: int64 = 1781918434515; const r = id<number>(a); return r / 2; })() @@ number:890959217257.5
V7 @@ - @@ (() => { const a: int64 = 1781918434515; const xs: number[] = [a, 1.5]; return xs[0] + xs[1]; })() @@ number:1781918434516.5
V8 @@ - @@ (() => { const m = new Map<number, string>(); m.set(1781918434515, "z"); const a: int64 = 1781918434515; return m.get(a); })() @@ string:z
V9 @@ - @@ (() => { const a: int64 = 1781918434515; const o: Record<string, number> = { k: a }; return o.k; })() @@ number:1781918434515
V10 @@ function g(x: int64): string { return "i64"; } function g2(x: number): string { return "num"; } @@ (() => { const a: int64 = 5; return g(a) + g2(a); })() @@ string:i64num
V11 @@ function f(x: number): number { return x; } @@ (() => { const k = 1781918434515; return f(k); })() @@ number:1781918434515
V12 @@ function f(x: number): number { return x; } @@ hostLong() > 0 ? f(hostLong()) : 0 @@ number:1781918434515
V13 @@ function f(x: number): number { return x; } @@ f(hostLong()) / 2 @@ number:890959217257.5
J1 @@ - @@ (() => { const a: int64 = 7; const b: number = 1.5; const r = a ?? b; return r / 2; })() @@ number:3.5
J2 @@ - @@ (() => { const a: int64 = 1781918434515; const b: number = 1.5; const c: boolean = true; const r = c ? a : b; return r / 2; })() @@ number:890959217257.5
J3 @@ - @@ (() => { const a: int64 = 7; const b: number = 1.5; const r: number = true ? a : b; return r / 2; })() @@ number:3.5
J4 @@ - @@ (() => { const a: int64 = 7; const b: number = 1.5; const r = false ? a : b; return r / 2; })() @@ number:0.75
J5 @@ - @@ (() => { const a: int64 = 7; const b: int64 = 2; const r = a ?? b; return r / 2; })() @@ number:3.5
J6 @@ - @@ (() => { const a: int64 = 7; const b: number = 1.5; const r = b ?? a; return r / 2; })() @@ number:0.75
""";

    private const string NegativeCells = """
X1 @@ const x: number = 1n; @@ assign 1n to number
X2 @@ function f(x: number): number { return x; } export const y = f(1n); @@ pass 1n to number
X3 @@ function f(x: number): number { return x; } const b: bigint = 5n; export const y = f(b); @@ bigint var to number
X4 @@ function f(x: number): number { return x; } const u: uint64 = 5u64; export const y = f(u); @@ uint64 var to number
X5 @@ const x: int32 = 5000000000; @@ big literal to int32
X6 @@ const x: float32 = 5000000000; @@ big literal to float32
X7 @@ const a: int64 = 5i64; const x: int32 = a; @@ int64 to int32
X8 @@ const a: int64 = 5i64; const x: float32 = a; @@ int64 to float32
X9 @@ const f: number = 1.5; const i: int64 = f; @@ number to int64
X10 @@ function f(x: int64): int64 { return x; } const n: number = 5; export const y = f(n); @@ number var to int64 param
X11 @@ const a: int64 = 5i64; const x: uint64 = a; @@ int64 to uint64
""";

    private static readonly string[][] Rows = Cells.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0)
        .Select(l => l.Split(" @@ ")).ToArray();

    private static readonly string[][] NegRows = NegativeCells.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0)
        .Select(l => l.Split(" @@ ")).ToArray();

    public static IEnumerable<object[]> PositiveData() => Rows.Select(r => new object[] { r[0], r[1], r[2], r[3] });
    public static IEnumerable<object[]> NegativeData() => NegRows.Select(r => new object[] { r[0], r[1], r[2] });

    private static async Task<TypeSharpRuntime> BuildAsync(string source)
    {
        var dir = Directory.CreateTempSubdirectory("rt16-numlit-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "app.ts"), source);
            var b = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir);
            b.AddHostService("h", new LongHost());
            return await b.BuildAsync();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void TablesAreComplete()
    {
        Assert.Equal(53, Rows.Length);
        Assert.Equal(11, NegRows.Length);
    }

    [Theory]
    [MemberData(nameof(PositiveData))]
    public async Task Compiles_AndRunsLikeJs(string id, string decls, string expression, string expected)
    {
        if (decls == "-") decls = "";
        var source = decls + "\nexport function t(): any { const r: any = (" + expression + "); return typeof r + \":\" + String(r); }\n";
        string got;
        try
        {
            await using var rt = await BuildAsync(source);
            var v = rt.Invoke("t");
            got = v is TsStringValue s ? s.Value : v?.ToString() ?? "null";
        }
        catch (Exception e) { got = "EXC " + e.GetType().Name + ": " + e.Message; }
        if (id == "P18") { Assert.StartsWith("object:", got); return; }
        Assert.True(expected == got, $"{id}: {expression} => {got} (expected {expected})");
    }

    [Theory]
    [MemberData(nameof(NegativeData))]
    public async Task StillACompileError(string id, string source, string what)
    {
        var ex = await Record.ExceptionAsync(async () =>
        {
            await using var rt = await BuildAsync(source + "\nexport function t(): any { return 0; }\n");
        });
        Assert.True(ex is not null, $"{id}: {what} should not compile");
    }
}
