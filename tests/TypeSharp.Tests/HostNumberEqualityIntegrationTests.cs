using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.Interop.HostExports;
using TypeSharp.Interop.Marshalling;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// GC-04: one JS number and one bigint across the host boundary. Every cell compiles to
// `export function cN(): any { return F(<expr>); }` and is compared against `typeof v + ":" + String(v)`.
public sealed class HostNumberEqualityIntegrationTests : IAsyncLifetime
{
    private const string Cells = """
E1 | hl5() === hd5() | boolean:true
E2a | hl5() === hi5() | boolean:true
E2b | hi5() === hs5() | boolean:true
E2c | hl5() === 5 | boolean:true
E2d | hd5() === 5 | boolean:true
E3a | hl5() == hd5() | boolean:true
E3b | hl5() !== hd5() | boolean:false
E3c | hl5() != hd5() | boolean:false
E4a | hu() === hdu() | boolean:true
E4b | hu() === 4000000000 | boolean:true
E5a | hf15() === hd15() | boolean:true
E5b | hf15() === 1.5 | boolean:true
E5c | hdec125() === 1.25 | boolean:true
E6 | hlbigp1() === hdbig() | boolean:false
E7 | hlbig() === hdbig() | boolean:true
E8 | hlbigp1() === 9007199254740993 | boolean:true
E9a | (() => { const a: any = 9007199254740993; const b: any = 9007199254740992.0; return a === b; })() | boolean:false
E9b | (() => { const a: any = 9007199254740993; const b: any = 9007199254740992.0; return a > b; })() | boolean:true
E9c | (() => { const a: any = 9007199254740993; const b: any = 9007199254740993; return a === b; })() | boolean:true
E9d | 9007199254740993 === 9007199254740992.0 | boolean:true
E9e | 9007199254740993 > 9007199254740992.0 | boolean:false
E10a | hlmax() === hd63() | boolean:false
E10b | hlmax() < hd63() | boolean:true
E11 | hlmin() === hdn63() | boolean:true
E12a | hnz() === 0 | boolean:true
E12b | 1 / hnz() | number:-Infinity
E13a | hnan() === hnan() | boolean:false
E13b | [hnan()].includes(hnan()) | boolean:true
E13c | [hnan()].indexOf(hnan()) | number:-1
E14a | hlmax() < hpinf() | boolean:true
E14b | hlmax() === hpinf() | boolean:false
E15a | typeof hl5() | string:number
E15b | typeof hd5() | string:number
E15c | typeof 5000000000 | string:number
E15d | typeof hul() | string:bigint
E15e | typeof hbi5() | string:bigint
E15f | typeof 5n | string:bigint
E16a | hul() === 76561198000000000 | boolean:false
E16b | hul() === 76561198000000000n | boolean:true
E16c | hul() === BigInt("76561198000000000") | boolean:true
E16d | hul() == 76561198000000000 | boolean:true
E17a | hbi5() === 5 | boolean:false
E17b | hbi5() === 5n | boolean:true
E17c | hbi5() == 5 | boolean:true
E17d | 5n == 1.5 | boolean:false
E17e | 5n == hpinf() | boolean:false
E17f | 5n < hpinf() | boolean:true
E17g | 1n === 1 | boolean:false
E17h | 1n == 1 | boolean:true
E17i | (() => { const a: any = 5n; return a < hnan(); })() | boolean:false
E17j | (() => { const a: any = 5n; return a >= hnan(); })() | boolean:false
E18a | hl5() === 5n | boolean:false
E18b | 5n === hl5() | boolean:false
C1 | (() => { const m = new Map<any, any>(); m.set(hl5(), "x"); return m.get(hd5()); })() | string:x
C2 | (() => { const s = new Set<any>(); s.add(hl5()); s.add(hd5()); s.add(5); return s.size; })() | number:1
C3a | (() => { const m = new Map<any, any>(); m.set(hul(), "x"); return m.get(76561198000000000n); })() | string:x
C3b | (() => { const m = new Map<any, any>(); m.set(hul(), "x"); return m.get(76561198000000000); })() | undefined:undefined
C4 | (() => { const s = new Set<any>(); s.add(hul()); s.add(BigInt("76561198000000000")); return s.size; })() | number:1
C5a | (() => { const m = new Map<any, any>(); m.set(5n, "b"); m.set(5, "n"); return m.size; })() | number:2
C5b | (() => { const m = new Map<any, any>(); m.set(5n, "b"); m.set(5, "n"); return `${m.get(5n)}${m.get(5)}`; })() | string:bn
C6a | (() => { const m = new Map<any, any>(); m.set(hlbigp1(), "a"); return m.get(hdbig()); })() | undefined:undefined
C6b | (() => { const m = new Map<any, any>(); m.set(hlbigp1(), "a"); return m.get(hlbigp1()); })() | string:a
C7a | [hd5()].indexOf(hl5()) | number:0
C7b | [hd5()].includes(hl5()) | boolean:true
C8a | (() => { switch (hl5()) { case 5.0: return "hit"; default: return "miss"; } })() | string:hit
C8b | (() => { switch (hd5()) { case 5: return "hit"; default: return "miss"; } })() | string:hit
C9 | [hl5(), 3, hd5(), 10].sort((a: any, b: any) => a - b).join(",") | string:3,5,5,10
C10 | [hl5(), 3, hd5(), 10].sort().join(",") | string:10,3,5,5
S1a | `${hl5()}|${hd5()}` | string:5|5
S1b | String(hlmax()) | string:9223372036854775807
S1c | String(hul()) | string:76561198000000000
N1a | Number.isInteger(hl5()) | boolean:true
N1b | Number.isFinite(hl5()) | boolean:true
N1c | Number.isInteger(hul()) | boolean:false
N1d | Number.isSafeInteger(hlbigp1()) | boolean:false
N1e | Number.isSafeInteger(hlbig()) | boolean:false
N1f | Number.isSafeInteger(9007199254740991) | boolean:true
N2 | Number(hlbigp1()) === hlbigp1() | boolean:false
J1a | JSON.parse("4000000000") === 4000000000 | boolean:true
J1b | JSON.parse("5") === hl5() | boolean:true
J2a | JSON.parse(String(hlbigp1())) === hlbigp1() | boolean:true
J2b | JSON.parse(String(hlmax())) === hlmax() | boolean:true
J2c | JSON.parse(String(hlmin())) === hlmin() | boolean:true
J3a | JSON.parse("9007199254740992") === hdbig() | boolean:true
J3b | JSON.parse("9007199254740993.0") === 9007199254740992.0 | boolean:true
J3c | JSON.parse("1e3") === 1000 | boolean:true
J4a | JSON.parse("9223372036854775808") === hd63() | boolean:true
J4b | 1 / JSON.parse("-0") | number:-Infinity
J5 | JSON.stringify({a: hlbigp1(), b: hd5()}) | string:{"a":9007199254740993,"b":5}
J6a | (() => { try { JSON.parse("[".repeat(64) + "]".repeat(64)); return "ok"; } catch (e: any) { return e.name; } })() | string:ok
J6b | (() => { try { JSON.parse("[".repeat(65) + "]".repeat(65)); return "ok"; } catch (e: any) { return e.name; } })() | string:RangeError
J6c | (() => { try { JSON.parse('"' + "a".repeat(1048574) + '"'); return "ok"; } catch (e: any) { return e.name; } })() | string:ok
J6d | (() => { try { JSON.parse('"' + "a".repeat(1048575) + '"'); return "ok"; } catch (e: any) { return e.name; } })() | string:RangeError
J6e | (() => { try { JSON.parse("{"); return "ok"; } catch (e: any) { return e.name; } })() | string:SyntaxError
A1a | hl5() / 2 | number:2.5
A1b | hd5() / 2 | number:2.5
A1c | hi3() / 2 | number:1.5
A2a | hl5() * 1.5 | number:7.5
A2b | hl5() + hf15() | number:6.5
A2c | hl5() - hd15() | number:3.5
A2d | hl5() % 3 | number:2
A2e | -hl5() | number:-5
A3a | hl5() / 0 | number:Infinity
A3b | -hl5() / 0 | number:-Infinity
A3c | hd5() / 0 | number:Infinity
A3d | hl5() % 0 | number:NaN
A3e | (hl5() - hl5()) / (hl5() - hl5()) | number:NaN
A4a | hl5() < hd15() | boolean:false
A4b | hd15() < hl5() | boolean:true
A4c | hd15() <= 1.5 | boolean:true
A4d | hd15() > 1 | boolean:true
A4e | hnan() < 1 | boolean:false
A4f | hnan() >= 1 | boolean:false
A5a | hlmax() - 1 === 9223372036854775806 | boolean:true
A5b | hlbigp1() + 1 === 9007199254740994 | boolean:true
A5c | hlmax() + 1 === hd63() | boolean:true
A5d | hlmax() * 2 === 18446744073709551616.0 | boolean:true
A6a | (() => { let q: any = hd15(); q++; return q; })() | number:2.5
A6b | (() => { let m: any = hlmax(); m++; return m === hd63(); })() | boolean:true
A6c | (() => { let k: any = hl5(); k--; return k; })() | number:4
A6d | (() => { let k: any = hi5(); k++; return k; })() | number:6
A6e | (() => { let k: any = hl5(); return ++k; })() | number:6
A6f | (() => { let k: any = hl5(); return k++; })() | number:5
A6g | (() => { const o: any = { n: hd15() }; o.n++; return o.n; })() | number:2.5
A6h | (() => { const a: any = [hd15()]; a[0]--; return a[0]; })() | number:0.5
A7a | hul() + 1 === 76561198000000001n | boolean:true
A7b | typeof (hul() + 1) | string:bigint
A7c | hulmax() + 1 === 18446744073709551616n | boolean:true
A7d | hulmax() > 5 | boolean:true
A7e | (hul() - hul()) === 0n | boolean:true
A7f | hbi5() * 2 === 10n | boolean:true
A7g | typeof (hbi5() * 2) | string:bigint
A7h | typeof (hul() & 255n) | string:bigint
A7i | typeof (hul() >> 8n) | string:bigint
A7j | 1n + hl5() === 6n | boolean:true
A7k | typeof -hul() | string:bigint
A8a | (() => { try { hul() * 1.5; return "no-throw"; } catch (e: any) { return e.name; } })() | string:TypeError
A8b | (() => { try { hbi5() + 0.5; return "no-throw"; } catch (e: any) { return e.name; } })() | string:TypeError
A9a | (() => { try { hbi5() / 0n; return "no-throw"; } catch (e: any) { return e.name; } })() | string:RangeError
A9b | (() => { try { hul() % 0n; return "no-throw"; } catch (e: any) { return e.name; } })() | string:RangeError
A10a | hdec125() + 1 | number:2.25
A10b | hdec125() * 2 | number:2.50
A10c | hdec1() / 3 | number:0.3333333333333333333333333333
A10d | hdec1() / 0 | number:Infinity
A11a | (() => { let q: any = hd15(); q += 1; return q; })() | number:2.5
A11b | (() => { let q: any = hd15(); q *= 2; return q; })() | number:3
A11c | (() => { let q: any = hl5(); q /= 2; return q; })() | number:2.5
A11d | (() => { let q: any = hl5(); q -= 0.5; return q; })() | number:4.5
A11e | (() => { const o: any = { f: hd5() }; o.f -= 0.5; return o.f; })() | number:4.5
A11f | (() => { const a: any = [hl5()]; a[0] /= 2; return a[0]; })() | number:2.5
A11g | (() => { let q: any = hl5(); q %= 3; return q; })() | number:2
A11h | (() => { let s: any = "a"; s += 1; return s; })() | string:a1
A11i | (() => { let q: any = hi3(); q += hi3(); return q; })() | number:6
A12a | hi3() + hi3() | number:6
A12b | typeof (hi3() - hi3()) | string:number
B1a | bp(hl5()) | string:bigint:true:false
B1b | bp(hi5()) | string:bigint:true:false
B1c | bp(hul()) | string:bigint:false:false
B1d | bp(hbi5()) | string:bigint:true:false
B3a | (() => { const a: any = hl5(); return a == "5"; })() | boolean:false
B3b | (() => { const a: any = hl5(); return a == null; })() | boolean:false
B3c | (() => { const a: any = hl5(); return a == undefined; })() | boolean:false
D4a | (() => { const x: bigint = hl5() as any; return typeof (x as any) + ":" + ((x as any) === (5n as any)); })() | string:bigint:true
D4b | (() => { let x: bigint = 1n; x = hl5() as any; return typeof (x as any) + ":" + ((x as any) === (5n as any)); })() | string:bigint:true
D4c | (() => { const f = (n: bigint): any => typeof (n as any) + ":" + ((n as any) === (5n as any)); return f(hl5()); })() | string:bigint:true
D4d | gbp(hl5()).next().value | string:bigint:true
D4e | (() => { const o: { id: bigint } = { id: 0n }; o.id = hl5() as any; return typeof (o.id as any) + ":" + ((o.id as any) === (5n as any)); })() | string:bigint:true
D4f | (() => { const o: { id: bigint } = { id: hl5() as any }; return typeof (o.id as any) + ":" + ((o.id as any) === (5n as any)); })() | string:bigint:true
D4g | (() => { const a: bigint[] = [hl5() as any]; return typeof (a[0] as any) + ":" + ((a[0] as any) === (5n as any)); })() | string:bigint:true
D4h | (() => { const r = (): bigint => hl5() as any; const x = r(); return typeof (x as any) + ":" + ((x as any) === (5n as any)); })() | string:bigint:true
D4i | (() => { const o: { id: bigint } = { id: 0n }; const a: any = hl5(); o.id = a; return typeof (o.id as any) + ":" + ((o.id as any) === (5n as any)); })() | string:bigint:true
D4j | dflt(1n) | string:bigint:true
G1 | (() => { const g = gdyn(hl5(), hd15()); return String(g.next().value) + "," + String(g.next().value) + "," + String(g.next().value) + "," + String(g.next().value); })() | string:-5,3.5,3.3333333333333335,6
CQ1 | (() => { let q: any = hd15() + 9; const incA1 = () => { q++; }; incA1(); return q; })() | number:11.5
CQ2 | (() => { let q: any = hd15() + 9; const decA2 = () => { q--; }; decA2(); return q; })() | number:9.5
CQ3 | (() => { let q: any = hd15() + 9; const preA3 = (): any => ++q; return preA3() + ":" + q; })() | string:11.5:11.5
CQ4 | (() => { let q: any = hd15() + 9; const postA4 = (): any => q++; return postA4() + ":" + q; })() | string:10.5:11.5
CQ5 | (() => { let q: any = hlmax(); const incA5 = () => { q++; }; incA5(); return q === hd63(); })() | boolean:true
CQ6 | (() => { let q: any = hl5(); const decA6 = () => { q--; }; decA6(); return q; })() | number:4
CQ7 | (() => { let q: any = hi5(); const incA7 = () => { q++; }; incA7(); return q; })() | number:6
CQ8 | (() => { let q: any = hd15() + 9; const mulA8 = () => { q *= 2; q += 1; }; mulA8(); return q; })() | number:22
CP1 | (() => { try { let q: any = hul(); q += 1.5; return "no-throw"; } catch (e: any) { return e.name; } })() | string:TypeError
CP2 | (() => { try { let q: any = 5n; q += 0.5; return "no-throw"; } catch (e: any) { return e.name; } })() | string:TypeError
CP3 | (() => { let q: any = hl5(); q += 1.5; return q; })() | number:6.5
CP4 | (() => { try { let q: any = hul(); q -= 1.5; return "no-throw"; } catch (e: any) { return e.name; } })() | string:TypeError
CP5 | (() => { let q: any = hul(); q += 1; return q === 76561198000000001n; })() | boolean:true
D4k | (() => { const k = new K(); return typeof (k.id as any) + ":" + ((k.id as any) === (5n as any)); })() | string:bigint:true
D4l | bp(hd5()) | string:number:false:true
A13a | "a" + hul() | string:a76561198000000000
A13b | hul() + "a" | string:76561198000000000a
A13c | "a" + 5n | string:a5
""";

    private static readonly string[][] Rows = Cells.Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(l => l.TrimEnd('\r'))
        .Where(l => l.Trim().Length > 0 && !l.StartsWith('#'))
        .Select(l => l.Split(" | "))
        .ToArray();

    private TypeSharpRuntime? _runtime;

    public static IEnumerable<object[]> CellData() => Rows.Select((r, i) => new object[] { i, r[0], r[1], r[2] });

    public async Task InitializeAsync()
    {
        var sb = new StringBuilder();
        sb.AppendLine("function F(v: any): any { return typeof v + \":\" + String(v); }");
        sb.AppendLine("function bp(x: bigint): any { return typeof (x as any) + \":\" + ((x as any) === (5n as any)) + \":\" + ((x as any) === (5 as any)); }");
        sb.AppendLine("function dflt(n: bigint, m: bigint = 5 as any): any { return typeof (m as any) + \":\" + ((m as any) === (5n as any)); }");
        sb.AppendLine("function* gdyn(a: any, b: any): any { yield -a; yield a - b; yield a / b; let q: any = a; q++; yield q; }");
        sb.AppendLine("class K { id: bigint = hl5() as any; }");
        sb.AppendLine("function bpa(x: bigint): any { return typeof (x as any) + \":\" + ((x as any) === (5n as any)); }");
        sb.AppendLine("function* gbp(x: bigint): any { yield typeof (x as any) + \":\" + ((x as any) === (5n as any)); }");
        sb.AppendLine("async function abp(x: bigint): Promise<any> { return typeof (x as any) + \":\" + ((x as any) === (5n as any)); }");
        for (int i = 0; i < Rows.Length; i++)
            sb.AppendLine($"export function c{i}(): any {{ return F({Rows[i][1]}); }}");
        var dir = Directory.CreateTempSubdirectory("gc04-cells-").FullName;
        await File.WriteAllTextAsync(Path.Combine(dir, "app.ts"), sb.ToString());
        var b = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir);
        void R(string n, object v) => b.RegisterHostFunction("h", n, _ => Marshaller.FromManaged(v));
        R("hl5", 5L); R("hd5", 5.0); R("hi5", 5); R("hi3", 3); R("hs5", (short)5); R("hu", 4000000000u); R("hdu", 4000000000.0);
        R("hf15", 1.5f); R("hd15", 1.5); R("hdec125", 1.25m); R("hdec1", 1m); R("hlbig", 9007199254740992L); R("hlbigp1", 9007199254740993L); R("hdbig", 9007199254740992.0);
        R("hlmax", long.MaxValue); R("hlmin", long.MinValue); R("hd63", 9223372036854775808.0); R("hdn63", -9223372036854775808.0);
        R("hnz", -0.0); R("hnan", double.NaN); R("hpinf", double.PositiveInfinity); R("hul", 76561198000000000UL); R("hulmax", ulong.MaxValue);
        R("hsm", 5L); R("hbi5", new BigInteger(5)); R("hd0", 0.0); R("hl0", 0L);
        _runtime = await b.BuildAsync();
    }

    public async Task DisposeAsync()
    {
        if (_runtime is not null) await _runtime.DisposeAsync();
    }

    [Fact]
    public void TableHasEveryAppendixCell() => Assert.Equal(191, Rows.Length);

    [Fact]
    public void HostLongIsTypedInt64AndUlongStaysBigInt()
    {
        var registry = new HostRegistry();
        registry.RegisterFunction(new HostFunctionDescriptor("h", "retLong", typeof(long), null, _ => null));
        registry.RegisterFunction(new HostFunctionDescriptor("h", "retUlong", typeof(ulong), null, _ => null));
        var symbols = registry.CreateGlobalSymbols();
        Assert.Equal(TsType.Int64, symbols["retLong"].Type);
        Assert.Equal(TsType.BigInt, symbols["retUlong"].Type);
    }

    [Theory]
    [MemberData(nameof(CellData))]
    public void Cell(int index, string id, string expression, string expected)
    {
        string got;
        try
        {
            var v = _runtime!.Invoke($"c{index}");
            got = v is TsStringValue s ? s.Value : v?.ToString() ?? "null";
        }
        catch (Exception e) { got = "EXC " + e.GetType().Name + ": " + e.Message; }
        Assert.True(expected == got, $"{id}: {expression} => {got} (expected {expected})");
    }
}
