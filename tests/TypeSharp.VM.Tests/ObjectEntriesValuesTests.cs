using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// RT-13-b: Object.values / Object.entries and the widened sources shared with Object.keys.
public sealed class ObjectEntriesValuesTests
{
    private const string Prelude = """
        function J(v: any): string { return JSON.stringify(v); }
        function failure(f: () => any): string {
            try { f(); return "none"; } catch (e) { const x: any = e; return x.name + ":" + x.message; }
        }
        """;

    private static string Run(string body, string entry = "main", params TsValue[] args)
    {
        var module = Compile(Prelude + body);
        var result = new Vm().Execute(module, entry, args);
        return Assert.IsType<TsStringValue>(result).Value;
    }

    [Fact]
    public void ObjectLiteralOrderIntegerKeysFirst()
    {
        Assert.Equal("""[["1","y"],["2","x"],["b",1],["a",2]]|["y","x",1,2]|["1","2","b","a"]""", Run("""
            function main(): string {
                const o: any = { b: 1, 2: "x", a: 2, 1: "y" };
                return J(Object.entries(o)) + "|" + J(Object.values(o)) + "|" + J(Object.keys(o));
            }
            """));
    }

    [Fact]
    public void UndefinedValuedKeyIsPresentAndDeleteReAddMovesToEnd()
    {
        Assert.Equal("""[["a",1],["c",null]]|2|true|["b",2,"a",9]""", Run("""
            function main(): string {
                const o: any = { a: 1, c: undefined };
                const e = Object.entries(o);
                const p: any = { a: 1, b: 2 };
                delete p.a; p.a = 9;
                return J(e) + "|" + e.length + "|" + (Object.values(o)[1] === undefined) + "|" + J(Object.entries(p).reduce((acc: any[], pair) => { acc.push(pair[0]); acc.push(pair[1]); return acc; }, []));
            }
            """));
    }

    [Fact]
    public void ClassInstancesEnumerateFieldsInDeclarationOrder()
    {
        Assert.Equal("""["x","y"]|[1,2]|[["x",1],["y",2]]|["a","b","c"]|["p"]""", Run("""
            class P { x: number = 1; y: number = 2; m(): number { return 1; } }
            class B { a: number = 1; b: number = 2; }
            class D extends B { c: number = 3; constructor() { super(); } }
            class U { p: number = 1; q: number; }
            function main(): string {
                const p = new P();
                return J(Object.keys(p)) + "|" + J(Object.values(p)) + "|" + J(Object.entries(p)) + "|" +
                    J(Object.keys(new D())) + "|" + J(Object.keys(new U()));
            }
            """));
    }

    [Fact]
    public void SpreadRestAndIntegerKeysOnUntrackedObjectsSortIntegersFirst()
    {
        Assert.Equal("""["1","z","b"]|["1","2","b"]|[]""", Run("""
            class Q { b: number = 1; }
            function main(): string {
                const a: any = { z: 1, 1: 5 };
                const s: any = { ...a, b: 2 };
                const q: any = new Q();
                q["2"] = 3; q["1"] = 4;
                const { z, ...rest } = { z: 1 };
                return J(Object.keys(s)) + "|" + J(Object.keys(q)) + "|" + J(Object.keys(rest));
            }
            """));
    }

    [Fact]
    public void DeletedFromUntrackedObjectIsRefusedBecauseOrderIsUnreliable()
    {
        Assert.Equal("TypeError:Object.keys: object lost a property; enumeration order unknown|TypeError:Object.values: object lost a property; enumeration order unknown|TypeError:Object.entries: object lost a property; enumeration order unknown", Run("""
            class Q { a: number = 1; b: number = 2; }
            function main(): string {
                const q: any = new Q();
                delete q.a;
                return failure(() => Object.keys(q)) + "|" + failure(() => Object.values(q)) + "|" + failure(() => Object.entries(q));
            }
            """));
    }

    [Fact]
    public void ArraysStringsAndPrimitives()
    {
        Assert.Equal("""[7,9]|[["0","a"],["1","b"]]|[]|[]|["x","y"]|[["0",7],["2",9]]""", Run("""
            function main(): string {
                const sparse: any[] = [7, 8, 9];
                delete sparse[1];
                return J(Object.values(sparse)) + "|" + J(Object.entries("ab")) + "|" + J(Object.values(5 as any)) + "|" +
                    J(Object.entries(true as any)) + "|" + J(Object.values("xy")) + "|" + J(Object.entries(sparse));
            }
            """));
    }

    [Fact]
    public void NullAndUndefinedThrowNodeMessage()
    {
        const string message = "TypeError:Cannot convert undefined or null to object";
        Assert.Equal($"{message}|{message}|{message}|{message}|{message}", Run("""
            function nothing(): any { return undefined; }
            function main(): string {
                const n: any = null;
                const u: any = nothing();
                return failure(() => Object.values(n)) + "|" + failure(() => Object.entries(u)) + "|" +
                    failure(() => Object.keys(n)) + "|" + failure(() => Object.keys(u)) + "|" +
                    failure(() => Object.keys());
            }
            """));
    }

    [Fact]
    public void TypedResultsForRecordsAndArrays()
    {
        Assert.Equal("""a=x;b=y;|xy|["a","b"]|3""", Run("""
            function main(): string {
                const r: Record<string, string> = { a: "x", b: "y" };
                r["c"] = "z"; delete r["c"];
                const values: string[] = Object.values(r);
                const entries: [string, string][] = Object.entries(r);
                let s = "";
                for (const [k, v] of Object.entries(r)) { s += k + "=" + v + ";"; }
                const numbers: Record<string, number> = { n: 1, m: 2 };
                const total: number = Object.values(numbers).reduce((a, b) => a + b, 0);
                const names: string[] = entries.map(([k, v]) => k);
                return s + "|" + values.join("") + "|" + J(names) + "|" + total;
            }
            """));
    }

    [Fact]
    public void TypingRejectsWrongElementTypesAndNullLiterals()
    {
        Assert.Contains(Errors("""
            function f(): void { const r: Record<string, string> = { a: "x" }; const n: number[] = Object.values(r); }
            """), e => e.Contains("string[]") || e.Contains("number[]"));
        Assert.Contains(Errors("function f(): void { Object.entries(null); }"), e => e.Contains("null or undefined"));
        Assert.Contains(Errors("function f(): void { Object.values(undefined); }"), e => e.Contains("null or undefined"));
        Assert.Contains(Errors("function f(): void { Object.values(); }"), e => e.Contains("exactly one argument"));
        Assert.Empty(Errors("function f(): void { const e = Object.entries; const k = Object.values; e({ a: 1 }); k({ a: 1 }); }"));
    }

    [Fact]
    public void AliasedStaticsKeepWorking()
    {
        Assert.Equal("""[["a",1]]|[1]""", Run("""
            function main(): string {
                const e = Object.entries; const v = Object.values; const o = Object;
                return J(e({ a: 1 })) + "|" + J(o.values({ a: 1 }));
            }
            """));
    }

    [Fact]
    public void ResultsAreOrdinaryOwnedArrays()
    {
        Assert.Equal("3|true|k,1,extra|k,1", Run("""
            function main(): string {
                const o: any = { k: 1 };
                const e = Object.entries(o);
                const pair: any[] = e[0];
                pair.push("extra");
                const more = Object.values(o);
                more.push(5); more.push(6);
                return more.length + "|" + Array.isArray(pair) + "|" + pair.join(",") + "|" + Object.entries(o)[0].join(",");
            }
            """));
    }

    // ---- accounting: exact-fit succeeds, one byte (or step) less fails ----

    private static (bool Ok, string Name) Attempt(BytecodeModule module, string entry, long memory, long instructions)
    {
        var vm = new Vm(new VMRuntimeLimits { MaximumMemoryBytes = memory, MaximumInstructions = instructions });
        try
        {
            var result = vm.Execute(module, entry);
            return (result is TsArrayValue, result?.ToString() ?? "");
        }
        catch (InvalidOperationException ex) { return (false, ex.Message); }
    }

    private static long MinimumMemory(BytecodeModule module, string entry)
    {
        long low = 0, high = 1 << 20;
        Assert.True(Attempt(module, entry, high, 10_000_000).Ok);
        while (low < high)
        {
            long mid = (low + high) / 2;
            if (Attempt(module, entry, mid, 10_000_000).Ok) high = mid; else low = mid + 1;
        }
        return low;
    }

    private static long MinimumInstructions(BytecodeModule module, string entry)
    {
        long low = 0, high = 100_000;
        Assert.True(Attempt(module, entry, 1 << 20, high).Ok);
        while (low < high)
        {
            long mid = (low + high) / 2;
            if (Attempt(module, entry, 1 << 20, mid).Ok) high = mid; else low = mid + 1;
        }
        return low;
    }

    [Fact]
    public void MemoryBoundaryIsExactAndOrderedByResultSize()
    {
        var module = Compile("""
            function keys(): any { const o = { b: 1, a: 2 }; return Object.keys(o); }
            function values(): any { const o = { b: 1, a: 2 }; return Object.values(o); }
            function entries(): any { const o = { b: 1, a: 2 }; return Object.entries(o); }
            function entriesOfText(): any { return Object.entries("ab"); }
            function valuesOfText(): any { return Object.values("ab"); }
            function keysOfText(): any { return Object.keys("ab"); }
            """);
        long keys = MinimumMemory(module, "keys"), values = MinimumMemory(module, "values"),
            entries = MinimumMemory(module, "entries");
        foreach (var (name, limit) in new[] { ("keys", keys), ("values", values), ("entries", entries) })
        {
            Assert.True(Attempt(module, name, limit, 10_000_000).Ok);
            Assert.False(Attempt(module, name, limit - 1, 10_000_000).Ok);
        }
        // Two own keys that already exist: keys = 160 + 2*(8+32) + scratch (32 + 2*24),
        // values = 160 + 2*8 + scratch (32 + 2*32), entries adds two pair arrays of
        // 160 + 16 + 32 each plus their two outer slots (same scratch as values).
        Assert.Equal(48, keys - values);
        Assert.Equal(416, entries - values);

        long keysText = MinimumMemory(module, "keysOfText"), valuesText = MinimumMemory(module, "valuesOfText"),
            entriesText = MinimumMemory(module, "entriesOfText");
        // Generated index strings (32 + 48) per key, plus per value for a string source; no scratch.
        Assert.Equal(keysText, valuesText); // 160 + 2 * (8 + 32 + 48) either way
        Assert.Equal(512, entriesText - valuesText); // outer 176 + 2 * (208 + 48 + 80) against 160 + 2 * 88
    }

    [Fact]
    public void InstructionBoundaryIsExact()
    {
        var module = Compile("""
            function values(): any { const o = { b: 1, a: 2, c: 3 }; return Object.values(o); }
            function entries(): any { const o = { b: 1, a: 2, c: 3 }; return Object.entries(o); }
            """);
        foreach (string name in new[] { "values", "entries" })
        {
            long min = MinimumInstructions(module, name);
            Assert.True(Attempt(module, name, 1 << 20, min).Ok);
            var failed = Attempt(module, name, 1 << 20, min - 1);
            Assert.False(failed.Ok);
            Assert.Contains("Execution limit exceeded", failed.Name);
        }
    }

    [Fact]
    public void MemoryLimitSurfacesAsCatchableRangeErrorWithTheFunctionName()
    {
        var module = Compile(Prelude + """
            function probe(o: any): string {
                return failure(() => Object.values(o)) + "|" + failure(() => Object.entries(o));
            }
            """);
        var vm = new Vm(new VMRuntimeLimits { MaximumMemoryBytes = 700 });
        var text = Assert.IsType<TsStringValue>(vm.Execute(module, "probe", [TsValue.FromString("A😀 and more text")])).Value;
        Assert.Equal("RangeError:Object.values exceeds supported memory limits|RangeError:Object.entries exceeds supported memory limits", text);
    }

    private static List<string> Errors(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var program = parser.Parse();
        var binder = new Binder();
        binder.Bind(program);
        return binder.Diagnostics.All.Where(d => d.Severity == TypeSharp.Syntax.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => d.Message).ToList();
    }

    private static BytecodeModule Compile(string source)
    {
        var parser = new TypeSharp.Syntax.Parser.Parser(new TypeSharp.Syntax.Lexer(source).Tokenize());
        var program = parser.Parse();
        Assert.Empty(parser.Diagnostics);
        var binder = new Binder();
        var bound = binder.Bind(program);
        Assert.False(binder.Diagnostics.HasErrors, string.Join("; ", binder.Diagnostics.All));
        var module = BytecodeCompiler.Compile(new IRGenerator().Generate(bound));
        BytecodeVerifier.Verify(module);
        return module;
    }
}
