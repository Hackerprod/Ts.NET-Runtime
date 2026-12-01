using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-26: unary `-` / `~` on bigint-class operands (bigint, uint64, bigint literals) must produce a real bigint
// (typeof "bigint", exact, no Float64 carrier), and `++`/`--` on bigint must stay bigint.
// Decisions: `-uint64` yields bigint; `~uint64` keeps the 64-bit wrap (documented asymmetry).
// Out of scope: `+x` TypeError (RT-26c), `**` on bigint (RT-26b) - no rows here.
// Each row is `id @@ declarations @@ expression @@ expected`; the generated export is
// `export function t(): any { const r: any = (<expression>); return typeof r + ":" + String(r); }`.
public sealed class NegativeBigIntLiteralTests
{
    private const string Cells = """
N1 @@ - @@ -5n @@ bigint:-5
N2 @@ - @@ -5n === -5n @@ boolean:true
N3 @@ - @@ (() => { const a = -5n; return a === -5n; })() @@ boolean:true
N4 @@ - @@ typeof -5n @@ string:bigint
N5 @@ - @@ -0n @@ bigint:0
N6 @@ - @@ 0n === -0n @@ boolean:true
N7 @@ - @@ -(5n) @@ bigint:-5
N8 @@ - @@ -(-5n) @@ bigint:5
N8b @@ - @@ - -5n @@ bigint:5
N8c @@ - @@ -(-(-5n)) @@ bigint:-5
N9 @@ - @@ 5n - -3n @@ bigint:8
N10 @@ - @@ -0x10n @@ bigint:-16
N10b @@ - @@ -0b101n @@ bigint:-5
N10c @@ - @@ -0o17n @@ bigint:-15
N10d @@ - @@ -0xFFn @@ bigint:-255
N11 @@ - @@ -5n < 3n @@ boolean:true
N12 @@ - @@ -5n >= -6n @@ boolean:true
N13 @@ - @@ -5n * -2n @@ bigint:10
N14 @@ - @@ -5n == -5 @@ boolean:true
N15 @@ - @@ -5n === -5 @@ boolean:false
N16 @@ - @@ (() => { const x = 7n; return -x; })() @@ bigint:-7
N17 @@ - @@ (() => { const x: bigint = 7n; return -x === -7n; })() @@ boolean:true
N17b @@ - @@ (() => { const x: bigint = 7n; const y: bigint = -x; return y; })() @@ bigint:-7
N18 @@ function f(x: bigint): bigint { return -x; } @@ f(5n) @@ bigint:-5
N19 @@ - @@ (() => { const x: any = 7n; return -x; })() @@ bigint:-7
N19b @@ - @@ (() => { const x: any = 7; return -x; })() @@ number:-7
N20 @@ - @@ (() => { const m = new Map<bigint, string>(); m.set(-5n, "a"); return m.get(-5n); })() @@ string:a
N21 @@ - @@ (() => { const s = new Set<bigint>(); s.add(-5n); return s.has(-5n); })() @@ boolean:true
N22 @@ - @@ -9223372036854775808n @@ bigint:-9223372036854775808
N23 @@ - @@ -18446744073709551615n @@ bigint:-18446744073709551615
N23b @@ - @@ -18446744073709551616n @@ bigint:-18446744073709551616
N24 @@ - @@ -5u64 @@ bigint:-5
N24b @@ - @@ -18446744073709551615u64 @@ bigint:-18446744073709551615
N25 @@ - @@ (() => { const x: uint64 = 5u64; return typeof -x; })() @@ string:bigint
N25b @@ - @@ (() => { const x: uint64 = 5u64; return -x; })() @@ bigint:-5
N26 @@ - @@ `${-5n}` @@ string:-5
N27 @@ - @@ String(-5n) + JSON.stringify([1]) @@ string:-5[1]
N28 @@ - @@ ~5n @@ bigint:-6
N28b @@ - @@ ~0n @@ bigint:-1
N28c @@ - @@ ~-1n @@ bigint:0
N28d @@ - @@ ~~5n @@ bigint:5
N28e @@ - @@ -~5n @@ bigint:6
N29 @@ - @@ ~(-5n) @@ bigint:4
N30 @@ - @@ (() => { const x = 5n; return ~x; })() @@ bigint:-6
N30b @@ - @@ (() => { const x: bigint = 5n; return ~x; })() @@ bigint:-6
N30c @@ - @@ ~5u64 @@ bigint:18446744073709551610
N31 @@ - @@ (() => { let x: bigint = 7n; x++; return x; })() @@ bigint:8
N32 @@ - @@ (() => { let x = 5n; x--; return x; })() @@ bigint:4
N33 @@ - @@ (() => { let x: bigint = 7n; --x; return x; })() @@ bigint:6
N34 @@ - @@ (() => { let x: bigint = 7n; const y = x--; return y; })() @@ bigint:7
N34b @@ - @@ (() => { let x: bigint = 7n; const y = ++x; return y; })() @@ bigint:8
N35 @@ - @@ typeof { a: -5n }.a @@ string:bigint
N35b @@ - @@ (() => { const x = -5n; return typeof x; })() @@ string:bigint
N36 @@ - @@ (-5n) / 2n @@ bigint:-2
N37 @@ - @@ (-5n) % 3n @@ bigint:-2
N38 @@ - @@ -5 @@ number:-5
N38b @@ - @@ -0 @@ number:0
N38c @@ - @@ 1 - -1 @@ number:2
N38d @@ - @@ -5000000000 @@ number:-5000000000
N38e @@ - @@ -(5i64) @@ number:-5
N38f @@ - @@ ~5 @@ number:-6
E1 @@ - @@ (() => { const o = { n: 5n }; o.n++; return o.n; })() @@ bigint:6
E1b @@ - @@ (() => { const o = { n: 5n }; o.n--; return o.n; })() @@ bigint:4
E2 @@ class C { n = 5n; inc(): bigint { this.n++; return this.n; } } @@ new C().inc() @@ bigint:6
E3 @@ class C { static n = 5n; static inc(): bigint { C.n++; return C.n; } } @@ C.inc() @@ bigint:6
E4 @@ let g = 5n; @@ (() => { g++; return g; })() @@ bigint:6
E4b @@ let g = 5n; @@ (() => { --g; return g; })() @@ bigint:4
E5 @@ - @@ (() => { const a = [5n]; a[0]++; return a[0]; })() @@ bigint:6
E5b @@ - @@ (() => { const a: bigint[] = [5n]; --a[0]; return a[0]; })() @@ bigint:4
E6 @@ - @@ (() => { const x: bigint | number = 5n; return typeof -x; })() @@ string:bigint
E6b @@ - @@ (() => { const x: bigint | number = 5n; return -x; })() @@ bigint:-5
E6c @@ - @@ (() => { const x: bigint | number = 5; return -x; })() @@ number:-5
E7 @@ function f(x: bigint | undefined): any { return -x!; } @@ f(5n) @@ bigint:-5
E8 @@ - @@ (() => { const x: any = 5n; return -(x as bigint); })() @@ bigint:-5
E9 @@ - @@ (() => { let y = -5n; y += 1n; return y; })() @@ bigint:-4
""";

    private const string NegativeCells = """
Z1 @@ const x: bigint = 5n; const z: number = -x; @@ -bigint is not number
Z2 @@ const x: bigint = 5n; const z: uint64 = -x; @@ -bigint is not uint64
Z3 @@ const x: uint64 = 5u64; const z: uint64 = -x; @@ -uint64 is bigint, not uint64
Z4 @@ const z: number = -5n; @@ -5n is not number
Z5 @@ const z: uint64 = -(5u64); @@ negated uint64 literal is not uint64
Z6 @@ const z = -5n ** 2n; @@ unary minus before ** is a syntax error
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
        var dir = Directory.CreateTempSubdirectory("rt26-negbig-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "app.ts"), source);
            return await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir).BuildAsync();
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void TablesAreComplete()
    {
        Assert.Equal(RowCount, Rows.Length);
        Assert.Equal(6, NegRows.Length);
    }

    private const int RowCount = 75;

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
