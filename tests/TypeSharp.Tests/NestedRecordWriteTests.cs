using Xunit;

namespace TypeSharp.Tests;

// RT-42: `Record<string, number>` is the general Record (TsRecordType), so nested and flat entry writes work.
public sealed class NestedRecordWriteTests
{
    private static Task<double> Body(string body) => Rt08Harness.Run<double>("export function main(): number { " + body + " }");

    [Fact]
    public async Task NestedLiteralKeyWrite() =>
        Assert.Equal(9, await Body("""
            const nested: Record<string, Record<string, number>> = { a: { x: 1 } };
            nested['a']['z'] = 9;
            return nested['a']['z'];
            """));

    [Fact]
    public async Task NestedDynamicKeysAndCompoundWrites() =>
        Assert.Equal(62, await Body("""
            const n: Record<string, Record<string, number>> = { a: { x: 1 } };
            const a = "a"; const x = "x"; const y = "y";
            n[a][x] += 5;
            n[a][y] = 2;
            return n[a][x] * 10 + n[a][y];
            """));

    [Fact]
    public async Task ThreeLevelWrite() =>
        Assert.Equal(1, await Body("""
            const n: Record<string, Record<string, Record<string, number>>> = { a: { b: {} } };
            n['a']['b']['c'] = 1;
            return n['a']['b']['c'];
            """));

    [Fact]
    public async Task DeleteNestedEntry() =>
        Assert.Equal(1, await Body("""
            const n: Record<string, Record<string, number>> = { a: { x: 1, y: 2 } };
            delete n['a']['x'];
            return n['a']['x'] === undefined && n['a']['y'] === 2 ? 1 : 0;
            """));

    [Fact]
    public async Task FlatWritesWithDynamicKeys()
    {
        Assert.Equal(4, await Body("const r: Record<string, number> = {}; const k = 'a'; r[k] = 3; r[k] += 1; return r[k];"));
        Assert.Equal(3, await Body("const r: Record<string, number> = { a: 1 }; r.a = 2; r.a++; return r.a;"));
        Assert.Equal(1, await Body("const r: Record<string, number> = { a: 1 }; r[1] = 5; return Object.keys(r).length - 1;"));
    }

    [Fact]
    public async Task CountingLoop() =>
        Assert.Equal(2, await Body("""
            const c: Record<string, number> = {};
            for (const w of ["a", "b", "a"]) c[w] = (c[w] ?? 0) + 1;
            return c["a"];
            """));

    [Fact]
    public async Task RecordOfArraysPush() =>
        Assert.Equal(2, await Body("""
            const r: Record<string, number[]> = {};
            for (const w of ["a", "a"]) { if (r[w] === undefined) r[w] = []; r[w].push(4); }
            return r["a"].length;
            """));

    [Fact]
    public async Task LogicalAssignmentInitializesRows() =>
        Assert.Equal(7, await Body("""
            const n: Record<string, Record<string, number>> = {};
            for (const k of ["p", "p"]) { n[k] ??= {}; n[k]["z"] = (n[k]["z"] ?? 0) + 3; }
            n["q"] ??= {};
            n["q"]["w"] = 1;
            return n["p"]["z"] + n["q"]["w"];
            """));

    [Fact]
    public async Task InnerRecordAliasWritesThrough() =>
        Assert.Equal(4, await Body("""
            const n: Record<string, Record<string, number>> = { a: { x: 1 } };
            const inner: Record<string, number> = n['a'];
            inner['y'] = 4;
            return n['a']['y'];
            """));

    [Fact]
    public async Task ObjectKeysAfterWrite() =>
        Assert.Equal(2, await Body("const r: Record<string, number> = { a: 1 }; r['b'] = 2; return Object.keys(r).length;"));

    [Fact]
    public async Task ObjectFromEntriesOfNumbersIsWritable() =>
        Assert.Equal(3, await Body("""
            const e: [string, number][] = [["a", 1]];
            const r = Object.fromEntries(e);
            r["b"] = 2;
            return r["a"] + r["b"];
            """));

    [Fact]
    public async Task JsonParseAndAnyFlowIntoRecords() =>
        Assert.Equal(3, await Body("""
            const r: Record<string, number> = JSON.parse('{"a":1}');
            const o: any = { b: 2 };
            const s: Record<string, number> = o;
            return r["a"] + s["b"];
            """));

    // GC-13 rejected the keys `constructor` and `toString` as inherited slots; they are own entries now.
    [Fact]
    public async Task ConstructorAndToStringAreOrdinaryKeys() =>
        Assert.Equal(5, await Body("""
            const r: Record<string, number> = { constructor: 2, toString: 3 };
            const k = "constructor";
            r[k] += 0;
            return r["constructor"] + r.toString;
            """));

    // Absent keys read as undefined at run time (RT-25) though the static type is number: `+ 1` is 1, not NaN.
    // Pinned so that a later change (NaN, or a checked read) is deliberate.
    [Fact]
    public async Task AbsentKeyArithmeticReadsAsZero()
    {
        Assert.Equal(1, await Body("const r: Record<string, number> = {}; return r['zz'] + 1;"));
        Assert.Equal(1, await Body("const r: Record<string, number> = {}; const k = 'zz'; r[k]++; return r[k];"));
    }

    // RT-55 stage 1: a store through an absent inner row is a catchable TypeError, as in JS (it was a silent
    // no-op through RT-42). The row stays absent; initialise rows first (`n[k] ??= {}`).
    [Fact]
    public async Task WriteThroughAbsentInnerRowThrowsTypeError() =>
        Assert.Equal(11, await Body("""
            const n: Record<string, Record<string, number>> = {};
            let r = 0;
            try { n["q"]["z"] = 1; r = 1; } catch (e) { r = e instanceof TypeError ? 10 : 20; }
            return r + (n["q"] === undefined ? 1 : 0);
            """));

    [Fact]
    public async Task WriteThroughInitialisedInnerRowStillWorks() =>
        Assert.Equal(1, await Body("""
            const n: Record<string, Record<string, number>> = {};
            n["q"] ??= {};
            n["q"]["z"] = 1;
            return n["q"]["z"];
            """));

    [Fact]
    public void ValueTypeIsStillChecked()
    {
        Assert.Contains(Rt08Harness.Errors("const r: Record<string, number> = {}; r['a'] = 'x';"),
            e => e.Contains("Cannot assign ''x'' to variable of type 'number'"));
        Assert.Contains(Rt08Harness.Errors("const r: Record<string, Record<string, number>> = {}; r['a']['b'] = 'x';"),
            e => e.Contains("Cannot assign ''x'' to variable of type 'number'"));
        Assert.Contains(Rt08Harness.Errors("const r: Record<string, number> = {}; r.a = null;"),
            e => e.Contains("Cannot assign"));
        Assert.Contains(Rt08Harness.Errors("const r: Record<string, number> = {}; const s: Record<string, string> = r;"),
            e => e.Contains("Record<string, number>") && e.Contains("Record<string, string>"));
        Assert.Contains(Rt08Harness.Errors("const r: Record<string, number> = { a: 'x' };"),
            e => e.Contains("Property 'a'"));
    }

    [Fact]
    public void WideningTargetsAreAccepted() =>
        Assert.Empty(Rt08Harness.Errors("""
            const r: Record<string, number> = { a: 1 };
            const w: Record<string, number | string> = r;
            const a: Record<string, any> = r;
            """));
}
