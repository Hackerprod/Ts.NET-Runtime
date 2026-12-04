using TypeSharp.Hosting;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: `super(...xs)`. Every expected value is the output of Node.
public sealed class DerivedSpreadSuperTests
{
    public static TheoryData<string, string, string> Calls => new()
    {
        { "base_with_a_constructor", """
            class A { r: string; constructor(a: number, b: number = 7) { this.r = a + "," + b; } }
            class B extends A { constructor(xs: number[]) { super(...xs); } }
            export function run(): string { return new B([1, 2]).r + "|" + new B([3]).r + "|" + new B([4, 5, 6]).r; }
            """, "1,2|3,7|4,5" },
        { "a_rest_parameter_over_fixed_ones", """
            class W { items: number[]; constructor(a: number, b: number) { this.items = [a, b]; } }
            class W2 extends W { constructor(...xs: number[]) { super(...xs); } }
            export function run(): string { return JSON.stringify(new W2(1, 2).items); }
            """, "[1,2]" },
        { "casts_around_the_spread_argument", """
            class W { items: number[]; constructor(a: number, b: number) { this.items = [a, b]; } }
            class R { items: number[]; constructor(...a: number[]) { this.items = a; } }
            class W2 extends W { constructor(...xs: number[]) { super(...(xs as [number, number])); } }
            class W3 extends W { constructor(...xs: any[]) { super(...(xs as any)); } }
            class R2 extends R { constructor(...xs: number[]) { super(...(xs as number[])); } }
            class E extends Error { constructor(...xs: string[]) { super(...(xs as [string])); } }
            export function run(): string { return JSON.stringify(new W2(1, 2).items) + JSON.stringify(new W3(3, 4).items) + JSON.stringify(new R2(5, 6).items) + new E("m").message; }
            """, "[1,2][3,4][5,6]m" },
        { "rest_parameters_and_mixed_arguments", """
            class A { r: string; constructor(...a: number[]) { this.r = a.join("-") + "/" + a.length; } }
            class B extends A { constructor(...a: number[]) { super(...a); } }
            class C extends B { constructor() { super(0, ...[1, 2], 3, ...[]); } }
            export function run(): string { return new B().r + " " + new B(1, 2, 3).r + " " + new C().r; }
            """, "/0 1-2-3/3 0-1-2-3/4" },
        { "base_without_a_constructor", """
            let n: number = 0;
            function args(): number[] { n++; return [1, 2]; }
            class A { k(): string { return "k" + n; } }
            class M extends A {}
            class B extends M { v: string = "v" + n; constructor() { super(...args()); } }
            export function run(): string { const b = new B(); return b.k() + b.v; }
            """, "k1v1" },
        { "inherited_constructor_through_a_class_without_one", """
            class A { r: string; constructor(x: string) { this.r = x; } }
            class M extends A {}
            class B extends M { constructor() { super(...["v"]); } }
            export function run(): string { return new B().r; }
            """, "v" },
        { "fields_and_parameter_properties", """
            class A { r: string; constructor(a: number, b: number = 7) { this.r = a + "," + b; } }
            class B extends A { z: string = "z" + this.r; constructor(public q: number, xs: number[]) { super(...xs); } }
            export function run(): string { const b = new B(5, [1]); return b.r + b.z + b.q + Object.keys(b).join(""); }
            """, "1,7z1,75rqz" },
        { "builtin_error_bases", """
            class E extends Error { constructor(...a: string[]) { super(...a); } }
            class F extends RangeError { code: number = 3; constructor(a: any[]) { super(...a); } }
            export function run(): string {
              const e = new E("m"); const f: any = new F(["x", { cause: "c" }]); const g = new E();
              return [e.message, e.name, f.message, f.name, "" + f.code, f.cause, "[" + g.message + "]", "" + (g instanceof Error), "" + Object.keys(g).length].join(",");
            }
            """, "m,Error,x,RangeError,3,c,[],true,0" },
        { "builtin_error_with_empty_spreads", """
            class E extends Error { constructor() { super(...[]); } }
            class G extends Error { constructor() { super("a", ...[]); } }
            export function run(): string { return "[" + new E().message + "]" + new G().message; }
            """, "[]a" },
        { "script_error_chain", """
            class E extends Error { constructor(...a: string[]) { super(...a); this.name = "E"; } }
            class H extends E {}
            class I extends H { constructor(a: string[]) { super(...a); } }
            export function run(): string { return String(new H("q")) + "|" + String(new I(["r"])); }
            """, "E: q|E: r" },
        { "other_iterables", """
            class A { r: string; constructor(a: string, b: string) { this.r = a + b; } }
            class B extends A { constructor(x: any) { super(...x); } }
            export function run(): string { return new B(new Set(["s", "t"])).r + new B("hi").r; }
            """, "sthi" },
        { "not_iterable", """
            class A { constructor(a?: number) {} }
            class B extends A { constructor(x: any) { super(...x); } }
            export function run(): string { try { new B(null); } catch (e: any) { return "" + (e instanceof TypeError); } return "no"; }
            """, "true" },
        { "from_an_arrow", """
            class A { r: string; constructor(a: number) { this.r = "" + a; } }
            class B extends A { constructor() { const call = () => super(...[8]); call(); } }
            export function run(): string { return new B().r; }
            """, "8" },
        { "repeated_class_name_with_a_constructor", """
            class A { r: string; constructor(a: number) { this.r = "" + a; } }
            class B extends A { constructor() { super(...[4]); } }
            function g(): string { class A {} return "g"; }
            export function run(): string { return new B().r + g(); }
            """, "4g" },
        { "user_class_called_Error", """
            class Error { r: string; constructor(a: string) { this.r = a; } }
            class B extends Error { constructor() { super(...["u"]); } }
            export function run(): string { return new B().r; }
            """, "u" },
        { "implicit_constructor_over_a_rest_base", """
            class A { r: string; constructor(h: string, ...a: number[]) { this.r = h + a.join("-") + "/" + a.length; } }
            class B extends A {}
            class C extends B { w: number = 1; }
            export function run(): string { return new B("a", 1, 2).r + " " + new C("c").r + " " + new C("d", 5).w; }
            """, "a1-2/2 c/0 1" },
        { "implicit_constructor_over_an_error_with_a_rest_parameter", """
            class F extends Error { constructor(public code: number, ...a: string[]) { super(a.join("-") + a.length); } }
            class G extends F {}
            export function run(): string { return new G(7, "a", "b").message; }
            """, "a-b2" },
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
        _ = name;
        await using var runtime = await BuildAsync(("app.ts", source));
        var image = RoundTrip(runtime.ActiveGeneration!.Modules["app"].Bytecode);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var init in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, init, context: context);
        Assert.Equal(expected, vm.Execute(image, "run", context: context)?.ToString());
    }

    [Fact]
    public async Task AcrossModules()
    {
        const string library = """
            export class A { r: string; constructor(a: number, ...b: number[]) { this.r = a + "/" + b.join(""); } }
            export class N {}
            """;
        const string app = """
            import { A, N } from "./library";
            class B extends A { constructor(xs: number[]) { super(1, ...xs); } }
            class C extends N { v: string; constructor() { super(...[1]); this.v = "c"; } }
            class D extends A {}
            export function run(): string { return new B([2, 3]).r + new C().v + new D(7, 8, 9).r; }
            """;
        Assert.Equal("1/23c7/89", await RunAsync(("library.ts", library), ("app.ts", app)));
    }

    // A base without a constructor that the image cannot follow fails as `super()` does.
    [Fact]
    public async Task ARepeatedBaseNameWithoutAConstructorFails()
    {
        await using var runtime = await BuildAsync(("app.ts", """
            class A {}
            class B extends A { constructor() { super(...[4]); } }
            function g(): void { class A {} }
            export function run(): string { new B(); return ""; }
            """));
        var error = await Assert.ThrowsAnyAsync<Exception>(() => runtime.InvokeAsync<string>("app", "run"));
        Assert.Contains("Function 'A::.ctor' not found", error.ToString());
    }

    // The operand is the target of a CALL with the receiver and the argument array, which older
    // runtimes reject when they load the image.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheVerifierRestrictsTheOperand(bool changeOpcode)
    {
        await using var runtime = await BuildAsync(("app.ts",
            "class A {} class B extends A { constructor() { super(...[1]); } } export function run(): string { return \"\"; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var function = image.Functions[image.FunctionIndex["B::.ctor"]];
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

    public static TheoryData<string, string, string, string, string> Reloads => new()
    {
        { "the_base_gains_a_constructor",
            "export class A { r: string = \"none\"; }",
            "import { A } from \"./base\"; class B extends A { constructor() { super(...[\"x\"]); } } export function run(): string { return new B().r; }",
            "export class A { r: string; constructor(a: string) { this.r = a; } }", "none>x" },
        { "the_base_loses_its_constructor",
            "export class A { r: string; constructor(a: string) { this.r = a; } }",
            "import { A } from \"./base\"; class B extends A { constructor() { super(...[\"x\"]); } } export function run(): string { return new B().r; }",
            "export class A { r: string = \"none\"; }", "x>none" },
        { "the_base_constructor_gains_a_rest_parameter",
            "export class A { r: string; constructor(a: string) { this.r = a; } }",
            "import { A } from \"./base\"; class B extends A {} export function run(): string { return new B(\"x\").r; }",
            "export class A { r: string; constructor(a: string, ...n: string[]) { this.r = a + n.length; } }", "x>x0" },
    };

    [Theory]
    [MemberData(nameof(Reloads))]
    public async Task Reloading(string name, string baseSource, string appSource, string changed, string expected)
    {
        _ = name;
        var directory = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            void Write(string file, string source) => File.WriteAllText(Path.Combine(directory.FullName, file + ".ts"), source);
            Write("base", baseSource);
            Write("app", appSource);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var errors = new List<string>();
            runtime.ReloadError += (_, e) => errors.Add(e.ModuleName);
            var before = await runtime.InvokeAsync<string>("app", "run");
            Write("base", changed);
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, "base.ts")));
            Assert.Equal(expected, before + ">" + await runtime.InvokeAsync<string>("app", "run"));
            Assert.Empty(errors);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        return BytecodeSerializer.Deserialize(stream);
    }
}
