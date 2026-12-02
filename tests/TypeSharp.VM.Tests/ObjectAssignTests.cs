using TypeSharp.IR;
using TypeSharp.Semantics.Binder;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using TypeSharp.VM.Memory;
using Xunit;
using Vm = TypeSharp.VM.Interpreter.Interpreter;

namespace TypeSharp.VM.Tests;

// RT-13-c: Object.assign, Object.hasOwn / hasOwnProperty, Object.fromEntries and the freeze diagnostic.
public sealed class ObjectAssignTests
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
    public void AssignReturnsTargetMergesInOrderAndLaterSourcesWin()
    {
        Assert.Equal("""true|{"a":3,"b":2}|["a","b"]|2""", Run("""
            function main(): string {
                const t = { a: 1 };
                const r = Object.assign(t, { b: 2 }, { a: 3 });
                return (r === t) + "|" + J(r) + "|" + J(Object.keys(r)) + "|" + r.b;
            }
            """));
    }

    [Fact]
    public void AssignSkipsNullishSourcesAndHandlesIntegerKeys()
    {
        Assert.Equal("""{"a":1}|["1","b"]|["0","1"]|{"0":"x","1":"y"}""", Run("""
            function nothing(): any { return undefined; }
            function main(): string {
                const n: any = null;
                const a = Object.assign({}, n, nothing(), { a: 1 });
                const b = Object.assign({}, { b: 1, 1: "x" });
                const c: any = Object.assign({}, ["x", "y"]);
                const d: any = Object.assign({}, "xy");
                return J(a) + "|" + J(Object.keys(b)) + "|" + J(Object.keys(c)) + "|" + J(d);
            }
            """));
    }

    [Fact]
    public void AssignIntoClassInstanceAndFromClassInstanceWithoutAccessors()
    {
        Assert.Equal("""{"x":1,"y":9,"z":5}|{"p":7}""", Run("""
            class P { x: number = 1; y: number = 2; }
            class G { p: number = 7; get hidden(): number { return 1; } m(): number { return 2; } }
            function main(): string {
                const p: any = new P();
                Object.assign(p, { y: 9, z: 5 });
                return J(p) + "|" + J(Object.assign({}, new G()));
            }
            """));
    }

    [Fact]
    public void AssignSourceThatIsAlsoTheTargetAndUndefinedValuesStayPresent()
    {
        Assert.Equal("""["a","b"]|true|1""", Run("""
            function main(): string {
                const o: any = { a: 1, b: 2 };
                Object.assign(o, o);
                const u: any = Object.assign({}, { k: undefined });
                return J(Object.keys(o)) + "|" + ("k" in u) + "|" + Object.keys(u).length;
            }
            """));
    }

    [Fact]
    public void AssignErrors()
    {
        Assert.Equal("TypeError:Cannot convert undefined or null to object|TypeError:Object.assign requires a supported ordinary value|TypeError:Object.assign requires a supported ordinary value", Run("""
            function main(): string {
                const n: any = null;
                const num: any = 5;
                const arr: any = [1];
                return failure(() => Object.assign(n, { a: 1 })) + "|" + failure(() => Object.assign(num, { a: 1 })) + "|" +
                    failure(() => Object.assign(arr, { a: 1 }));
            }
            """));
    }

    [Fact]
    public void AssignResultIsTypedAsIntersectionOrMergedLiteral()
    {
        Assert.Equal("3|x|2", Run("""
            interface A { a: number }
            interface B { b: string }
            function main(): string {
                const a: A = { a: 3 };
                const b: B = { b: "x" };
                const both = Object.assign(a, b);
                const lit = Object.assign({ n: 1 }, { m: 2 });
                return both.a + "|" + both.b + "|" + lit.m;
            }
            """));
        Assert.Contains(Errors("""
            function f(): void { const r = Object.assign({ a: 1 }, { b: 2 }); const z: string = r.b; }
            """), e => e.Contains("string"));
        Assert.Contains(Errors("function f(): void { Object.assign(null, {}); }"), e => e.Contains("object target"));
        Assert.Contains(Errors("function f(): void { Object.assign(5, {}); }"), e => e.Contains("object target"));
        Assert.Contains(Errors("function f(): void { const a: number[] = []; Object.assign(a, {}); }"), e => e.Contains("object target"));
    }

    [Fact]
    public void HasOwnForObjectsArraysStringsAndInheritedNames()
    {
        Assert.Equal("true|false|true|false|true|true|false|true|true|false|false", Run("""
            class P { x: number = 1; m(): number { return 1; } }
            function main(): string {
                const o: any = { a: undefined, b: 2 };
                const arr: any[] = [1, 2];
                const p = new P();
                return [Object.hasOwn(o, "a"), Object.hasOwn(o, "toString"), Object.hasOwn(o, "b"), Object.hasOwn(o, "zz"),
                    Object.hasOwn(arr, 1), Object.hasOwn(arr, "length"), Object.hasOwn(arr, 2), Object.hasOwn("ab", 1),
                    Object.hasOwn(p, "x"), Object.hasOwn(p, "m"), Object.hasOwn(5 as any, "x")].join("|");
            }
            """));
    }

    [Fact]
    public void HasOwnPropertyMethodLowersForAnyClassAndRecordReceivers()
    {
        Assert.Equal("true|false|true|false|true", Run("""
            class P { x: number = 1; }
            function main(): string {
                const o: any = { a: 1 };
                const p = new P();
                const r: Record<string, string> = { k: "v" };
                return [o.hasOwnProperty("a"), o.hasOwnProperty("toString"), p.hasOwnProperty("x"), p.hasOwnProperty("y"), r.hasOwnProperty("k")].join("|");
            }
            """));
    }

    [Fact]
    public void HasOwnPropertyLowersThroughCastsParenthesesAndNonNullReceivers()
    {
        Assert.Equal("true|false|true|true|true", Run("""
            class P { x: number = 1; }
            function main(): string {
                const o: any = { a: 1 };
                const p: P | null = new P();
                const q = { a: 1 };
                return [(o as any).hasOwnProperty("a"), ((o)).hasOwnProperty("zz"), (q as any).hasOwnProperty("a"),
                    (p as any).hasOwnProperty("x"), p!.hasOwnProperty("x")].join("|");
            }
            """));
    }

    [Fact]
    public void CallingAnAnyLocalOrDestructuredHandlerYieldsAny()
    {
        Assert.Equal("a2,b3", Run("""
            function main(): string {
                const table: Record<string, (x: number) => number> = { a: (x: number) => x + 1, b: (x: number) => x + 2 };
                let s = "";
                for (const [n, h] of Object.entries(table)) { s += n + h(n === "a" ? 1 : 1) + ","; }
                const pair: [string, (x: number) => number] = ["z", (x: number) => x * 2];
                const [name, fn] = pair;
                return s.slice(0, -1) + (name === "z" && fn(2) === 4 ? "" : "!");
            }
            """));
    }

    [Fact]
    public void DeclaredHasOwnPropertyMemberWinsOverTheNative()
    {
        Assert.Equal("custom", Run("""
            class Own { hasOwnProperty(k: string): string { return "custom"; } }
            function main(): string { return new Own().hasOwnProperty("x"); }
            """));
    }

    [Fact]
    public void HasOwnPropertyOnUnsupportedReceiverKeepsAnError()
    {
        Assert.Contains(Errors("function f(): void { const a: number[] = []; a.hasOwnProperty(0); }"), e => e.Contains("hasOwnProperty"));
    }

    [Fact]
    public void HasOwnNullishAndKeyConversion()
    {
        Assert.Equal("TypeError:Cannot convert undefined or null to object|true|true", Run("""
            function main(): string {
                const n: any = null;
                const o: any = { "1": 1, "undefined": 2 };
                return failure(() => Object.hasOwn(n, "a")) + "|" + Object.hasOwn(o, 1) + "|" + Object.hasOwn(o, undefined as any);
            }
            """));
        Assert.Contains(Errors("function f(): void { const o: any = {}; Object.hasOwn(o, {}); }"), e => e.Contains("string or number property key"));
    }

    [Fact]
    public void FromEntriesBuildsOrderedObjectsAndDuplicatesOverwriteInPlace()
    {
        Assert.Equal("""{"1":"q","a":3,"b":2}|["1","a","b"]|["a","b"]|{"x":1}|3""", Run("""
            function main(): string {
                const a = Object.fromEntries([["a", 1], ["b", 2], ["a", 3], ["1", "q"]]);
                const o: any = { a: 1, b: 2 };
                const round: any = Object.fromEntries(Object.entries(o));
                const m = new Map<string, number>(); m.set("x", 1);
                const fromMap: any = Object.fromEntries(m);
                const pairs: [string, number][] = [["n", 3]];
                const typed: Record<string, number> = Object.fromEntries(pairs);
                return J(a) + "|" + J(Object.keys(a)) + "|" + J(Object.keys(round)) + "|" + J(fromMap) + "|" + Object.values(typed)[0];
            }
            """));
    }

    [Fact]
    public void FromEntriesErrors()
    {
        Assert.Equal("TypeError:Cannot convert undefined or null to object|TypeError:Iterator value a is not an entry object|TypeError:Object.fromEntries requires a supported ordinary value", Run("""
            function main(): string {
                const n: any = null;
                const bad: any = ["a"];
                const obj: any = { a: 1 };
                return failure(() => Object.fromEntries(n)) + "|" + failure(() => Object.fromEntries(bad)) + "|" +
                    failure(() => Object.fromEntries(obj));
            }
            """));
    }

    [Fact]
    public void FreezeHasAClearDiagnosticAndSiblingsStayUnknownMembers()
    {
        Assert.Contains(Errors("function f(): void { Object.freeze({}); }"), e => e.Contains("Object.freeze is not supported yet"));
        Assert.Contains(Errors("function f(): void { Object.isFrozen({}); }"), e => e.Contains("isFrozen"));
        Assert.Contains(Errors("function f(): void { Object.defineProperty({}, \"a\", {}); }"), e => e.Contains("defineProperty"));
    }

    // ---- accounting ----

    private static (bool Ok, string Message) Attempt(BytecodeModule module, string entry, long memory, long instructions)
    {
        var vm = new Vm(new VMRuntimeLimits { MaximumMemoryBytes = memory, MaximumInstructions = instructions });
        try { vm.Execute(module, entry); return (true, ""); }
        catch (InvalidOperationException ex) { return (false, ex.Message); }
    }

    private static long Minimum(BytecodeModule module, string entry, bool memory)
    {
        long low = 0, high = memory ? 1 << 20 : 200_000;
        bool Ok(long v) => memory ? Attempt(module, entry, v, 10_000_000).Ok : Attempt(module, entry, 1 << 20, v).Ok;
        Assert.True(Ok(high));
        while (low < high)
        {
            long mid = (low + high) / 2;
            if (Ok(mid)) high = mid; else low = mid + 1;
        }
        return low;
    }

    [Fact]
    public void AssignAndFromEntriesBoundariesAreExact()
    {
        var module = Compile("""
            function assignKeyed(): any { const s = { b: 1, a: 2, c: 3 }; return Object.assign({}, s); }
            function assignControl(): any { const s = { b: 1, a: 2, c: 3 }; return Object.assign({}, {}); }
            function assignText(): any { return Object.assign({}, "abc"); }
            function fromEntries(): any { return Object.fromEntries([["a", 1], ["b", 2]]); }
            function fromEntriesControl(): any { return Object.fromEntries([]); }
            """);
        foreach (string name in new[] { "assignKeyed", "fromEntries" })
        {
            long memory = Minimum(module, name, memory: true);
            Assert.True(Attempt(module, name, memory, 10_000_000).Ok);
            var failed = Attempt(module, name, memory - 1, 10_000_000);
            Assert.False(failed.Ok);
            Assert.Contains("exceeds supported memory limits", failed.Message);

            long steps = Minimum(module, name, memory: false);
            Assert.True(Attempt(module, name, 1 << 20, steps).Ok);
            Assert.Contains("Execution limit exceeded", Attempt(module, name, 1 << 20, steps - 1).Message);
        }
        // Keyed sources reserve their sort scratch (32 + 32 per key); the empty control does not.
        Assert.True(Minimum(module, "assignKeyed", memory: true) > Minimum(module, "assignControl", memory: true));
        Assert.True(Minimum(module, "fromEntries", memory: true) > Minimum(module, "fromEntriesControl", memory: true));
        // A string source needs no scratch at all, only per-key work.
        Assert.True(Attempt(module, "assignText", Minimum(module, "assignText", memory: true), 10_000_000).Ok);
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
