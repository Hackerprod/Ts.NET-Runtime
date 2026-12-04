using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: a method read as a value. Unless a comment says otherwise, every expected value is the output
// of Node.
public sealed class MemberCallValueTests
{
    public static TheoryData<string, string, string> Reads => new()
    {
        { "typed_read_gives_the_override_or_the_inherited_method", """
            class A { m(): string { return "A"; } n(): string { return "N"; } }
            class B extends A { m(): string { return "B"; } }
            class C extends B {}
            export function run(): string { const a: A = new C(); const f = a.m; const g = a.n; return f() + g() + [1, 2].map(a.m).join(""); }
            """, "BNBB" },
        { "a_method_passed_as_a_callback", """
            class A { items: number[] = [1, 2]; fmt(n: number): string { return n + "x"; } all(): string { return this.items.map(this.fmt).join(","); } }
            class B extends A { fmt(n: number): string { return n + "y"; } }
            export function run(): string { const b: A = new B(); return b.all(); }
            """, "1y,2y" },
        { "abstract_methods", """
            abstract class S { abstract area(): number; get(): () => number { return this.area; } }
            class Q extends S { area(): number { return 4; } }
            class R extends S { area(): number { return 5; } }
            export function run(): string { const l: S[] = [new Q(), new R()]; return l.map(s => { const f = s.area; return f(); }).join(",") + "|" + new R().get()(); }
            """, "4,5|5" },
        { "optional_declarations", """
            class A { m?(): string; }
            class B extends A { m(): string { return "B"; } }
            export function run(): string { const a: A = new A(); const b: A = new B(); return (a.m ? "y" : "n") + (b.m ? "y" : "n") + a.m?.() + b.m?.(); }
            """, "nyundefinedB" },
        { "through_an_interface", """
            interface I { m(): string; }
            class A implements I { m(): string { return "A"; } }
            class B extends A { m(): string { return "B"; } }
            export function run(): string { const i: I = new B(); const j: I = { m: (): string => "lit" }; const f = i.m; const g = j.m; return f() + g() + typeof f; }
            """, "Blitfunction" },
        { "by_name", """
            class A { m(): string { return "A"; } k(): string { return "K"; } }
            class B extends A { m(): string { return "B"; } }
            export function run(): string {
              const a: any = new B(); const f: any = a.m; const g: any = a["k"]; const { m, k } = a;
              const n: string = "m"; const { [n]: z, ...rest } = a;
              return "" + f() + g() + m() + k() + z() + typeof a.zz + Object.keys(rest).length;
            }
            """, "BKBKBundefined0" },
        { "in_and_own_keys", """
            class A { v: number = 1; m(): string { return "A"; } static s(): string { return "s"; } }
            class B extends A {}
            export function run(): string { const a: any = new B(); return "" + ("m" in a) + ("zz" in a) + ("s" in a) + typeof a.s + Object.keys(a).join() + JSON.stringify(a); }
            """, "truefalsefalseundefinedv{\"v\":1}" },
        { "equal_reads_are_one_value", """
            class A { m(): string { return "A"; } }
            class B extends A {}
            export function run(): string {
              const a: A = new A(); const b: A = new B(); const x: any = a;
              const s = new Set<any>(); s.add(a.m); s.add(a.m); s.add(x.m); s.add(x["m"]); s.add(b.m);
              const mp = new Map<any, number>(); mp.set(a.m, 1); mp.set(x.m, 2);
              return [String(a.m === a.m), String(a.m === x.m), String(a.m === b.m), "" + s.size, "" + mp.size, "" + mp.get(b.m), "" + [x.m].indexOf(a.m), String(s.has(b.m))].join();
            }
            """, "true,true,true,1,1,2,0,true" },
        { "overrides_are_different_values", """
            class A { m(): string { return "A"; } }
            class B extends A { m(): string { return "B"; } }
            export function run(): string { const a: A = new A(); const b: A = new B(); const c: A = new B(); const s = new Set<any>(); s.add(a.m); s.add(b.m); s.add(c.m); return String(a.m === b.m) + (b.m === c.m) + s.size; }
            """, "falsetrue2" },
        { "an_own_field_wins", """
            class A { m(): string { return "A"; } }
            class B extends A { m(): string { return "B"; } }
            export function run(): string { const b: A = new B(); const x: any = b; x.m = () => "F"; const f = b.m; x.k = 5; const a: A = new A(); (a as any).m = 5; const g: any = a.m; return f() + x.m() + g; }
            """, "FF5" },
        { "the_receiver_is_evaluated", """
            let n: number = 0;
            class A { m(): string { return "A"; } }
            function make(): A { n++; return new A(); }
            export function run(): string { const f = make().m; return n + f(); }
            """, "1A" },
        { "a_null_receiver", """
            class A { m(): string { return "A"; } }
            export function run(): string { const x: any = null; const a: A = x; try { const f = a.m; return "no"; } catch (e: any) { return String(e instanceof TypeError); } }
            """, "true" },
        { "an_optional_member_read", """
            class A { m(): string { return "A"; } }
            class B extends A { m(): string { return "B"; } }
            function pick(b: boolean): A | null { return b ? new B() : null; }
            export function run(): string { const f = pick(true)?.m; const g = pick(false)?.m; return typeof f + typeof g + (f ? f() : ""); }
            """, "functionundefinedB" },
        { "an_unrelated_instance_typed_as_the_class", """
            class A { m(): string { return "A"; } }
            class Z { m(): string { return "Z"; } }
            export function run(): string { const z: any = new Z(); const a: A = z; const f = a.m; return f(); }
            """, "Z" },
        { "a_literal_typed_as_the_class", """
            class A { v: number = 1; m(): string { return "A"; } }
            export function run(): string { const z: any = { v: 2, m: (): string => "lit" }; const a: A = z; const f = a.m; return f(); }
            """, "lit" },
        { "a_detached_method_has_no_this", """
            class A { v: string = "v"; m(): string { return this.v; } k(): string { return typeof this; } }
            export function run(): string { const a = new A(); const f = a.m; const g = (a as any).k; let r: string = ""; try { f(); } catch (e: any) { r = String(e instanceof TypeError); } return r + g(); }
            """, "trueundefined" },
        { "classes_called_like_builtins", """
            class Math { floor(n: number): string { return "user" + n; } }
            export function run(): string { const a: any = new Math(); const f = a.floor; return f(1); }
            """, "user1" },
        { "classes_called_value", """
            class value { static m(): string { return "s"; } k(): string { return "k"; } }
            export function run(): string { const a = new value(); const f = a.k; const h = value.m; return value.m() + f() + h(); }
            """, "sks" },
        { "error_subclasses", """
            class E extends Error { describe(): string { return "d"; } toString(): string { return "mine"; } }
            export function run(): string { const e: any = new E("m"); const f = e.describe; return f() + typeof e.toString + e.message + typeof e.nope; }
            """, "dfunctionmundefined" },
        { "stored_and_called_later", """
            class A { m(): string { return "m"; } }
            class B extends A { m(): string { return "bm"; } }
            class H { cb: () => string; constructor(c: () => string) { this.cb = c; } }
            export function run(): string { const b: A = new B(); const h = new H(b.m); return h.cb(); }
            """, "bm" },
        { "async_methods", """
            class A { async m(): Promise<string> { return "A"; } }
            class B extends A { async m(): Promise<string> { return "B"; } }
            export async function run(): Promise<string> { const a: A = new B(); const f = a.m; return await f(); }
            """, "B" },
        // Limit: nothing follows a generic base, so the typed read keeps the declared method.
        { "below_a_generic_base", """
            class G<T> { g(): string { return "g"; } }
            class S extends G<number> { n(): string { return "n"; } }
            export function run(): string { const s = new S(); const f = s.n; const a: any = s; return f() + typeof a.n + typeof a.g; }
            """, "nfunctionundefined" },
    };

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        // The probe of an async entry point returns a promise.
        if (name == "async_methods")
            return;
        await using var runtime = await BuildAsync(("app.ts", source));
        Assert.Equal(expected, Run(RoundTrip(runtime.ActiveGeneration!.Modules["app"].Bytecode)));
    }

    private const string Library = """
        export class A { m(): string { return "A"; } read(): () => string { return this.m; } }
        export class B extends A {}
        """;

    private const string User = """
        import { A, B } from "./base";
        class C extends B { m(): string { return "C"; } }
        export function run(): string { const c: A = new C(); const f = c.m; const g = c.read(); const a: any = new B(); const h = a.m; return f() + g() + h(); }
        """;

    [Fact]
    public async Task AcrossModules() => Assert.Equal("CCA", await RunAsync(("base.ts", Library), ("app.ts", User)));

    // A base compiled before the class lists: the typed read keeps the declared method.
    [Fact]
    public async Task AnImageWithoutTheTables()
    {
        await using var runtime = await BuildAsync(("base.ts", Library), ("app.ts",
            "import { A } from \"./base\"; export function run(): string { const a = new A(); const f = a.m; return f(); }"));
        var modules = runtime.ActiveGeneration!.Modules;
        var old = WithoutClassTables(modules["base"].Bytecode);
        Assert.Equal("A", Run(Link(new TsModule("base", "base.ts", old, 1), modules["app"])));
    }

    [Theory]
    [InlineData("export class A { m(): string { return \"A\"; } read(): () => string { return this.m; } } export class B extends A { m(): string { return \"B\"; } }", "CCA>CCB")]
    [InlineData("export class A { m(): string { return \"A2\"; } read(): () => string { return this.m; } } export class B extends A {}", "CCA>CCA2")]
    public async Task Reloading(string changed, string expected)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "base.ts"), Library);
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"), User);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var errors = new List<string>();
            runtime.ReloadError += (_, e) => errors.Add(e.ModuleName);
            var before = await runtime.InvokeAsync<string>("app", "run");
            File.WriteAllText(Path.Combine(directory.FullName, "base.ts"), changed);
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, "base.ts")));
            Assert.Equal(expected, before + ">" + await runtime.InvokeAsync<string>("app", "run"));
            Assert.Empty(errors);
        }
        finally { directory.Delete(recursive: true); }
    }

    // The operand is the target of a CALL with the receiver and the declared method, which older
    // runtimes reject when they load the image.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheVerifierRestrictsTheOperand(bool changeOpcode)
    {
        await using var runtime = await BuildAsync(("app.ts",
            "class A { m(): void {} } export function run(): string { const f = new A().m; return \"\"; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var function = image.Functions[image.FunctionIndex["run"]];
        int at = 0;
        while (function.Instructions[at] != Opcodes.Call)
            at += OpcodeFormats.InstructionSize(function.Instructions[at]);
        BytecodeVerifier.Verify(image);
        if (changeOpcode)
            function.Instructions[at] = Opcodes.CallVirt;
        else
            function.Instructions[at + 5] = 1;
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(image));
    }

    private static BytecodeModule Link(params TsModule[] modules)
    {
        var names = new HashSet<string>();
        return TypeSharpRuntime.CreateLinkedModule(
            new RuntimeGeneration(1, modules.ToDictionary(module => module.Name)), names, names);
    }

    private static BytecodeModule WithoutClassTables(BytecodeModule image) => new(image.Name, image.Functions
        .Where(f => !f.Name.Contains("TSNET.RT97/", StringComparison.Ordinal))
        .Select(f => new BytecodeFunction(f.Name, f.Instructions, f.ParameterCount, f.LocalCount, f.IsAsync,
            f.StringConstants.Where(s => s != "\u0001TSNET.RT97/method").ToArray(),
            f.IntegerConstants, f.DoubleConstants, f.DecimalConstants, f.OperandStackCapacity)).ToArray())
    { ClassLineage = image.ClassLineage };

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        return BytecodeSerializer.Deserialize(stream);
    }

    private static string? Run(BytecodeModule image)
    {
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var name in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, name, context: context);
        var entry = image.FunctionIndex.Keys.First(n => n == "run" || n.StartsWith("$module_app_", StringComparison.Ordinal) && n.EndsWith("_run", StringComparison.Ordinal));
        return vm.Execute(image, entry, context: context)?.ToString();
    }
}
