using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: `x.m?.(...)` and `x.m(...xs)` on methods. Unless a comment says otherwise, every expected value
// is the output of Node.
public sealed class MemberCallApplyTests
{
    public static TheoryData<string, string, string> Calls => new()
    {
        { "optional_calls_keep_this", """
            class C { v: string = "v"; run(): string { return this.v; } }
            interface I { run(): string; }
            export function run(): string { const c = new C(); const i: I = c; const a: any = c; return [c.run?.(), i.run?.(), a.run?.(), a?.run?.()].join(); }
            """, "v,v,v,v" },
        { "overrides_through_spread_and_optional_calls", """
            class B { m(x: number): string { return "B" + x; } n(): string { return "B"; } }
            class E extends B { m(x: number): string { return "E" + x; } n(): string { return "E"; } }
            export function run(): string { const b: B = new E(); const f = b.n; const xs: number[] = [1]; return f() + "," + b.m(...xs) + "," + b.n?.(); }
            """, "E,E1,E" },
        { "spread_calls_by_type", """
            class C { v: string = "v"; run(a: number, b: number): string { return this.v + a + b; } }
            interface I { run(a: number, b: number): string; }
            export function run(): string { const c = new C(); const i: I = c; const a: any = c; const xs: number[] = [1, 2]; return [c.run(...xs), i.run(...xs), a.run(...xs), c.run(0, ...[5])].join(); }
            """, "v12,v12,v12,v05" },
        { "abstract_and_optional_declarations", """
            abstract class S { abstract m(...a: number[]): string; go(): string { const xs: number[] = [1, 2]; return this.m(...xs) + this.m?.(3); } }
            class Q extends S { t: string = "q"; m(...a: number[]): string { return this.t + a.join(""); } }
            class A { o?(x: number): string; go(): string { return "" + this.o?.(1) + this.o?.(...[2]); } }
            class P extends A { y: string = "y"; o(x: number): string { return this.y + x; } }
            export function run(): string { const s: S = new Q(); const xs: number[] = [4]; return [s.go(), s.m(...xs), new A().go(), new P().go()].join(); }
            """, "q12q3,q4,undefinedundefined,y1y2" },
        { "arguments_of_an_absent_method", """
            let k: number = 0;
            function t(): number { k++; return 1; }
            class A { m?(x: number): string; n(x: number): string { return "n"; } }
            export function run(): string { const a: A = new A(); const r = a.m?.(t()); const b: any = new A(); b.zz?.(t()); b.n?.(t()); return "" + r + k; }
            """, "undefined1" },
        { "chains", """
            class A { v: string = "v"; m(a: number): string { return this.v + a; } }
            class B extends A { m(a: number): string { return "B" + this.v + a; } }
            class H { inner: A | null = null; }
            function pick(b: boolean): A | null { return b ? new B() : null; }
            export function run(): string {
              const xs: number[] = [1]; const p = pick(true); const n = pick(false); const h = new H(); const g = new H(); g.inner = new B();
              return "" + p?.m?.(1) + n?.m?.(1) + p?.m(...xs) + n?.m(...xs) + h.inner?.m?.(2) + g.inner?.m?.(2) + g.inner?.m(...xs).length + h.inner?.m(...xs).length + g?.inner?.m?.(...xs);
            }
            """, "Bv1undefinedBv1undefinedundefinedBv23undefinedBv1" },
        { "nullish_receivers", """
            class A { m(): string { return "A"; } }
            export function run(): string {
              const n: any = null; const a: A = n; let r: string = "";
              try { a.m?.(); } catch (e: any) { r += String(e instanceof TypeError); }
              try { n.m?.(); } catch (e: any) { r += String(e instanceof TypeError); }
              try { a.m(...[]); } catch (e: any) { r += String(e instanceof TypeError); }
              return r;
            }
            """, "truetruetrue" },
        { "own_members", """
            class A { v: string = "v"; m(): string { return this.v; } }
            export function run(): string { const a = new A(); const x: any = a; x.m = () => "F"; const r = "" + a.m?.() + a.m(...[]) + x.m?.(); x.m = undefined; return r + a.m?.(); }
            """, "FFFundefined" },
        { "a_stored_method_runs_on_the_object_it_is_called_on", """
            class A { v: string = "a"; m(): string { return this.v; } }
            export function run(): string { const a = new A(); const o: any = { v: "o", m: a.m }; const r: any[] = []; r.push(o.m()); r.push(o.m(...[])); r.push(o.m?.()); r.push(o?.m?.()); return r.join(); }
            """, "o,o,o,o" },
        { "literals_through_an_interface", """
            interface I { run(a: number, b: number): string; opt?(): string; }
            export function run(): string { const c: I = { run: (a: number, b: number): string => "" + a + b }; const xs: number[] = [1, 2]; return c.run(...xs) + c.run?.(3, 4) + c.opt?.(); }
            """, "1234undefined" },
        { "selectors_that_builtins_share", """
            class A { v: string = "v"; add(x: number): string { return this.v + x; } test(x: string): string { return this.v + x; } slice(x: number): string { return this.v + x; }
              next(x: number): string { return this.v + x; } get(x: number): string { return this.v + x; } toString(): string { return this.v; } valueOf(): string { return this.v; } getTime(): string { return this.v; } }
            export function run(): string {
              const a: any = new A(); const xs: any[] = [1]; const r: any[] = [];
              r.push(a.add(...xs)); r.push(a.add?.(2)); r.push(a.test(...xs)); r.push(a.test?.("t")); r.push(a.slice(...xs)); r.push(a.slice?.(3));
              r.push(a.next(...xs)); r.push(a.next?.(4)); r.push(a.get(...xs)); r.push(a.get?.(5)); r.push(a.toString?.()); r.push(a.valueOf(...[])); r.push(a.getTime?.());
              return r.join();
            }
            """, "v1,v2,v1,vt,v1,v3,v1,v4,v1,v5,v,v,v" },
        { "builtins_are_unchanged", """
            class N { static s(x: number): string { return "s" + x; } }
            export function run(): string {
              const a: any = [1, 2]; const s: any = "abc"; const m: any = new Map<string, number>(); const k: any[] = ["k", 1]; m.set(...k);
              const o: any = { f: (x: number) => x + 1 }; const r: any[] = [];
              r.push(o.f(...[1])); r.push(o.f?.(2)); r.push(o.g?.(2)); r.push(m.get?.("k")); r.push(s.charAt?.(1)); r.push(s.slice(...[1])); r.push(Math.max(...[1, 5])); r.push(N.s(...[1])); r.push(N.s?.(2));
              return r.join();
            }
            """, "2,3,,1,b,bc,5,s1,s2" },
        { "computed_keys", """
            class C { v: string = "v"; run(): string { return this.v; } }
            export function run(): string { const c: any = new C(); const k = "run"; const r: any[] = [c[k](), c[k]?.(), c[k](...[])]; return r.join(); }
            """, "v,v,v" },
        { "deep_recursion", """
            class A { walk(n: number): number { if (n <= 0) return 0; const r: any = this.walk?.(n - 1); return 1 + (r as number); }
              deep(n: number): number { if (n <= 0) return 0; const xs: number[] = [n - 1]; return 1 + this.deep(...xs); }
              forever(n: number): number { const r: any = this.forever?.(n + 1); return r as number; } }
            export function run(): string { const a = new A(); let r: string = "" + a.walk(5000) + "," + a.deep(5000); try { a.forever(0); } catch (e: any) { r += String(e instanceof RangeError); } return r; }
            """, "5000,5000true" },
        { "async_methods", """
            class A { v: string = "v"; async m(x: number): Promise<string> { await Promise.resolve(1); return this.v + x; } }
            export async function run(): Promise<string> { const a = new A(); const xs: number[] = [1]; return (await a.m(...xs)) + (await a.m?.(2)); }
            """, "v1v2" },
        // Limit: the classes of a repeated name are not followed, so the call keeps no receiver.
        { "repeated_class_names", """
            function g(): string { class C { m(): string { return "g"; } } return "" + new C().m?.(); }
            function h(): string { class C {} return "h"; }
            export function run(): string { return g() + h(); }
            """, "gh" },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        // The probe of an async entry point returns a promise.
        if (name == "async_methods")
            return;
        await using var runtime = await BuildAsync(("app.ts", source));
        Assert.Equal(expected, Run(RoundTrip(runtime.ActiveGeneration!.Modules["app"].Bytecode)));
    }

    private const string Library = """
        export class A { v: string = "A"; m(x: number): string { return this.v + x; } }
        export class B extends A {}
        """;

    private const string User = """
        import { A, B } from "./base";
        export function run(): string { const a: A = new B(); const x: any = a; const xs: number[] = [1]; return "" + a.m(...xs) + a.m?.(2) + x.m(...xs); }
        """;

    [Fact]
    public async Task AcrossModules() => Assert.Equal("A1A2A1", await RunAsync(("base.ts", Library), ("app.ts", User)));

    [Fact]
    public async Task Reloading()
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
            File.WriteAllText(Path.Combine(directory.FullName, "base.ts"),
                Library.Replace("extends A {}", "extends A { m(x: number): string { return \"B\" + this.v + x; } }"));
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, "base.ts")));
            Assert.Equal("A1A2A1>BA1BA2BA1", before + ">" + await runtime.InvokeAsync<string>("app", "run"));
            Assert.Empty(errors);
        }
        finally { directory.Delete(recursive: true); }
    }

    // The operands are targets of CALL with a receiver and a value, which older runtimes reject when
    // they load the image.
    [Theory]
    [InlineData("a.m?.()", false)]
    [InlineData("a.m?.()", true)]
    [InlineData("a.m(...[])", false)]
    [InlineData("a.m(...[])", true)]
    public async Task TheVerifierRestrictsTheOperands(string call, bool changeOpcode)
    {
        await using var runtime = await BuildAsync(("app.ts",
            $"class A {{ m(): void {{}} }} export function go(a: any): void {{ {call}; }} export function run(): string {{ return \"\"; }}"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var function = image.Functions[image.FunctionIndex["go"]];
        BytecodeVerifier.Verify(image);
        int at = 0;
        while (function.Instructions[at] != Opcodes.Call ||
               !MethodOperand.IsApply(function.StringConstants[BitConverter.ToInt32(function.Instructions, at + 1)]))
            at += OpcodeFormats.InstructionSize(function.Instructions[at]);
        if (changeOpcode)
            function.Instructions[at] = Opcodes.CallVirt;
        else
            function.Instructions[at + 5] = 1;
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(image));
    }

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
