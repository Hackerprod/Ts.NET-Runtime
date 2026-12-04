using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;
using MethodOperand = TypeSharp.IR.MethodOperand;

namespace TypeSharp.Tests;

// RT-97: reading a member as a value changes no result that was right before. Unless a comment says
// otherwise, every expected value is the output of Node.
public sealed class MemberCallCompatibilityTests
{
    public static TheoryData<string, string, string> Programs => new()
    {
        { "an_array_through_an_interface", """
            interface Sink { push(x: number): number; length: number }
            export function run(): string { const s: Sink = JSON.parse("[1]"); if (s.push) { s.push(2); } return `${s.length}`; }
            """, "2" },
        { "an_array_that_has_the_method", """
            interface J { join(s: string): string; indexOf(n: number): number }
            export function run(): string { const x: any = [5, 6]; const j: J = x; let o: string = ""; if (!j.join) { o = "nojoin"; } else { o = j.join("-"); } return o + (j.indexOf ? j.indexOf(6) : -9); }
            """, "5-61" },
        { "members_every_object_has", """
            interface P { toString(): string }
            class A {}
            export function run(): string {
              const e: any = new Error("m"); const a: P = new A() as any as P; const b: P = {} as any as P; const p: P = e;
              return (p.toString ? p.toString() : "no") + (a.toString ? "y" : "n") + (b.toString ? "y" : "n");
            }
            """, "Error: myy" },
        { "an_absent_optional_method", """
            interface S { go?(): string; n: number }
            class C { n: number = 1; }
            export function run(): string { const a: S = { n: 1 }; const b: S = new C(); let o: string = ""; if (!a.go) { o += "a"; } if (!b.go) { o += "b"; } return o + a.go?.() + b.go?.(); }
            """, "abundefinedundefined" },
        // Node: "1-2". The call fails as it did before the methods were values.
        { "an_optional_call_over_an_array", """
            interface L { join(s: string): string }
            export function run(): string { const x: any = [1, 2]; const a: L = x; try { return String(a.join?.("-")); } catch (e: any) { return String(e instanceof TypeError); } }
            """, "true" },
        { "a_literal_key", """
            class A { v: string = "a"; m(x: number): string { return this.v + x; } }
            export function run(): string { const b: any = new A(); const n: any = null; return `${b["m"]?.(1)} ${b?.["m"](2)} ${n?.["m"](3)} ${b["m"](...[4])}`; }
            """, "a1 a2 undefined a4" },
        { "a_literal_key_over_a_literal", """
            class A { m(): string { return "A"; } }
            export function run(): string { const b: any = { m: (x: number): string => "l" + x }; return `${b["m"]?.(1)} ${b["m"](2)}`; }
            """, "l1 l2" },
        { "an_asserted_function_field", """
            class A { v: string = "a"; m(): string { return this.v; } }
            class B { v: string = "b"; h?: () => string; k: any; }
            export function run(): string { const b = new B(); b.h = new A().m; b.k = b.h; return b.h!() + (b.k as () => string)(); }
            """, "bb" },
        { "json_leaves_methods_out", """
            class A { m(): string { return "A"; } }
            export function run(): string { const x = new A(); const y: any = new A(); return `${JSON.stringify({ g: x.m, h: y.m, k: 1 })} ${JSON.stringify([x.m, y.m])} ${JSON.stringify(x.m)} ${JSON.stringify(y.m)}`; }
            """, "{\"k\":1} [null,null] undefined undefined" },
        { "the_name_of_a_method", """
            class A { m(): string { return "A"; } }
            class B extends A {}
            export function run(): string { const x = new B(); const y: any = x; const f: any = x.m; return `${f.name} ${y.m.name} ${y["m"].name}`; }
            """, "m m m" },
    };

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        _ = name;
        await using var runtime = await BuildAsync(("app.ts", source));
        Assert.Equal(expected, Run(RoundTrip(runtime.ActiveGeneration!.Modules["app"].Bytecode)));
    }

    private const string ByName = """
        class A { v: string = "v"; n: number = 0; m(): string { return this.v; } bump(): void { this.n++; } }
        export function run(): string {
          const a: any = new A(); const k: string = "m"; const { m } = a; const { [k]: z, ...rest } = a;
          a.bump?.();
          return `${typeof a.m}|${typeof a["m"]}|${typeof a[k]}|${typeof m}|${typeof z}|${"m" in a}|${a.n}`;
        }
        """;

    [Fact]
    public async Task ReadsByNameGiveMethods() => Assert.Equal(
        "function|function|function|function|function|true|1", await RunAsync(("app.ts", ByName)));

    // An image of an older compiler has no read mark: its reads by name see fields only, as on the
    // runtime it was built for.
    [Fact]
    public async Task AnImageWithoutTheReadMark()
    {
        await using var runtime = await BuildAsync(("app.ts", ByName.Replace("a.bump?.();", "")));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        Assert.Equal("undefined|undefined|undefined|undefined|undefined|false|0", Run(RoundTrip(WithoutReadMarks(image))));
    }

    // Linked with an unmarked image, each function keeps its own reads.
    [Fact]
    public async Task MarkedAndUnmarkedImagesTogether()
    {
        await using var runtime = await BuildAsync(
            ("base.ts", "export class A { m(): string { return \"A\"; } } export function probe(a: any): string { return typeof a.m; }"),
            ("app.ts", "import { A, probe } from \"./base\"; export function run(): string { const a: any = new A(); return probe(a) + \"|\" + typeof a.m; }"));
        var modules = runtime.ActiveGeneration!.Modules;
        var old = WithoutReadMarks(modules["base"].Bytecode);
        Assert.Equal("undefined|function", Run(Link(new TsModule("base", "base.ts", old, 1), modules["app"])));
    }

    [Fact]
    public async Task OnlyReadsThatCanFindAMethodAreMarked()
    {
        await using var runtime = await BuildAsync(("app.ts", """
            interface D { m: number; list: number[] }
            class A { m(): string { return "A"; } }
            export function data(d: D, i: number): number { return d.m + d.list[i]; }
            export function other(a: any): any { return a.zz; }
            export function named(a: any): any { return a.m; }
            export function run(): string { return ""; }
            """));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        bool Marked(string name) => image.Functions[image.FunctionIndex[name]].StringConstants.Contains(MethodOperand.ReadsByName);
        Assert.False(Marked("data"));
        Assert.False(Marked("other"));
        Assert.True(Marked("named"));
    }

    // A method added to another module marks the reads of a module whose source did not change.
    [Fact]
    public async Task ReloadingAddsTheReadMark()
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "base.ts"), "export class A {}");
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"),
                "import { A } from \"./base\"; export function run(): string { const a: any = new A(); return typeof a.late; }");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var before = await runtime.InvokeAsync<string>("app", "run");
            File.WriteAllText(Path.Combine(directory.FullName, "base.ts"), "export class A { late(): void {} }");
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, "base.ts")));
            Assert.Equal("undefined>function", before + ">" + await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { directory.Delete(recursive: true); }
    }

    // Reading the same method again, or an interface member whose value is the receiver, allocates nothing.
    [Theory]
    [InlineData("const a: I = new B(); for (let i = 0; i < 20000; i++) { if (a.m) { n++; } }")]
    [InlineData("const a: any = new B(); for (let i = 0; i < 20000; i++) { if (a.m && a[\"m\"] && \"m\" in a) { n++; } }")]
    [InlineData("const a: A = new B(); for (let i = 0; i < 20000; i++) { const f = a.m; if (f && a.m?.() === \"B\") { n++; } }")]
    [InlineData("const a = new A(); for (let i = 0; i < 20000; i++) { const f = a.m; if (f) { n++; } }")]
    [InlineData("const x: any = [1]; const a: I = x; for (let i = 0; i < 20000; i++) { if (a.m) { n++; } }")]
    public async Task RepeatedReadsKeepTheMemoryQuota(string body)
    {
        var directory = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "app.ts"),
                "interface I { m(): string } class A { m(): string { return \"A\"; } } class B extends A { m(): string { return \"B\"; } } " +
                $"export function run(): string {{ let n: number = 0; {body} return \"\" + n; }}");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .ConfigureLimits(o => o.MaximumMemoryBytes = 200 * 1024).BuildAsync();
            Assert.Equal("20000", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task TheVerifierRestrictsTheInterfaceRead()
    {
        await using var runtime = await BuildAsync(("app.ts",
            "interface I { m(): void } export function run(): string { const a: I = { m: (): void => {} }; const f = a.m; return \"\"; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var function = image.Functions[image.FunctionIndex["run"]];
        int at = 0;
        while (function.Instructions[at] != Opcodes.Call)
            at += OpcodeFormats.InstructionSize(function.Instructions[at]);
        BytecodeVerifier.Verify(image);
        function.Instructions[at] = Opcodes.CallVirt;
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(image));
    }

    private static BytecodeModule WithoutReadMarks(BytecodeModule image) => new(image.Name, image.Functions
        .Select(f => new BytecodeFunction(f.Name, f.Instructions, f.ParameterCount, f.LocalCount, f.IsAsync,
            f.StringConstants.Where(s => s != MethodOperand.ReadsByName).ToArray(),
            f.IntegerConstants, f.DoubleConstants, f.DecimalConstants, f.OperandStackCapacity)).ToArray())
    { ClassLineage = image.ClassLineage };

    private static BytecodeModule Link(params TsModule[] modules)
    {
        var names = new HashSet<string>();
        return TypeSharpRuntime.CreateLinkedModule(
            new RuntimeGeneration(1, modules.ToDictionary(module => module.Name)), names, names);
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
