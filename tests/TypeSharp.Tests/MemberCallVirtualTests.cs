using TypeSharp.Hosting;
using TypeSharp.IR;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: a typed call runs the method the receiver's class overrides. Every expected value is the
// output of Node, except the rows of `Limits`.
public sealed class MemberCallVirtualTests
{
    private const string Pair = """
        class B { m(): string { return "B"; } }
        class E extends B { m(): string { return "E"; } }
        """;

    // The type name of a host object or of an error the runtime throws can be that of a subclass.
    [Fact]
    public async Task AHostObjectNamedAsASubclassRunsTheDeclaredMethod()
    {
        await using var runtime = await BuildAsync(("app.ts", """
            class Base { n: number = 0; who(): string { return "base:" + this.n; } }
            class Dto extends Base { who(): string { return "sub"; } }
            export function take(d: Base): string { return d.who() + new Dto().who(); }
            """));
        Assert.Equal("base:3sub", await runtime.InvokeAsync<string>("app", "take", new Dto { n = 3 }));
    }

    [Fact]
    public async Task AHostObjectNamedAsASubclassDoesNotRunItsBodylessMethod()
    {
        await using var runtime = await BuildAsync(("app.ts", """
            abstract class Base { abstract who(): string }
            class Dto extends Base { who(): string { return "sub"; } }
            export function take(d: Base): string { try { return d.who(); } catch (e: any) { return e.message; } }
            """));
        Assert.Equal("who is not a function", await runtime.InvokeAsync<string>("app", "take", new Dto { n = 3 }));
    }

    private sealed class Dto
    {
        public double n { get; set; }
    }

    [Theory]
    [InlineData("class A { m(): string { return \"A\"; } }", "m()")]
    [InlineData("class A { m(s: TemplateStringsArray): string { return \"A\"; } }", "m`q`")]
    [InlineData("abstract class A { abstract m(): string }", "m()")]
    public async Task ARuntimeErrorNamedAsASubclassDoesNotRunItsMethod(string baseClass, string call)
    {
        var declared = call == "m()" && baseClass.StartsWith("abstract", StringComparison.Ordinal) ? "!" : "A";
        var parameters = call == "m()" ? "" : "s: TemplateStringsArray";
        Assert.Equal(declared + "R", await RunAsync(("app.ts", $$"""
            {{baseClass}}
            class RangeError extends A { m({{parameters}}): string { return "R"; } }
            function f(a: A): string { try { return a.{{call}}; } catch (e) { return "!"; } }
            export function run(): string { let e: any = null; try { new Array(-1); } catch (x) { e = x; } return f(e) + f(new RangeError()); }
            """)));
    }

    [Fact]
    public async Task ACallThroughTheBaseTypeRunsTheOverride() =>
        Assert.Equal("EEB", await RunAsync(("app.ts", Pair + """

            function f(b: B): string { return b.m(); }
            export function run(): string { const b: B = new E(); return b.m() + f(new E()) + f(new B()); }
            """)));

    public static TheoryData<string, string, string> Calls => new()
    {
        { "this_in_the_base", """
            class B { r: string; m(): string { return "B"; } n(): string { return this.m() + [1].map(i => this.m()).join(""); }
              constructor() { this.r = this.m(); } }
            class E extends B { m(): string { return "E"; } }
            export function run(): string { return new E().n() + new E().r + new B().n(); }
            """, "EEEBB" },
        { "several_levels_and_siblings", """
            class A { m(): string { return "A"; } n(): string { return this.m(); } }
            class B extends A {}
            class C extends B { m(): string { return "C"; } }
            class D extends C {}
            class Z extends B { m(): string { return "Z"; } }
            export function run(): string { const a: A = new D(); const b: B = new Z(); const bb: B = new B(); return a.m() + a.n() + b.m() + b.n() + bb.m() + new D().n(); }
            """, "CCZZAC" },
        { "optional_receiver", """
            class B { m(): string { return "B"; } }
            class E extends B { m(): string { return "E"; } }
            class H { a: B | null = new E(); }
            function f(b: B | null): string { return "" + b?.m(); }
            export function run(): string { const h: H | null = new H(); return f(new E()) + f(null) + h?.a?.m() + h!.a!.m(); }
            """, "EundefinedEE" },
        { "initializers_constructors_and_accessors", """
            class A { f: string = this.m(); r: string; v: string = ""; constructor() { this.r = this.m(); }
              get x(): string { return this.m(); } set y(s: string) { this.v = this.m() + s; } m(): string { return "A"; } }
            class B extends A { w: string = "w"; m(): string { return "" + this.w; } }
            export function run(): string { const a: A = new B(); a.y = "!"; return a.f + a.r + a.x + a.v; }
            """, "undefinedundefinedww!" },
        { "async_override", """
            class B { async m(): Promise<string> { return "B"; } async n(): Promise<string> { return await this.m(); } }
            class E extends B { async m(): Promise<string> { await Promise.resolve(1); return "E"; } }
            export async function run(): Promise<string> { const b: B = new E(); return await b.m() + await b.n(); }
            """, "EE" },
        { "defaults_and_rest_of_the_override", """
            class B { m(a: string = "b", ...r: string[]): string { return "B" + a + r.length; } }
            class E extends B { m(a: string = "e", ...r: string[]): string { return "E" + a + r.length; } }
            export function run(): string { const b: B = new E(); return b.m() + b.m("x", "y", "z"); }
            """, "Ee0Ex2" },
        { "super_is_not_redirected", """
            class A { m(): string { return "A"; } }
            class B extends A { m(): string { return "B" + super.m(); } }
            class C extends B { m(): string { return "C" + super.m(); } }
            export function run(): string { const a: A = new C(); return a.m(); }
            """, "CBA" },
        { "builtin_member_names", """
            class B { get(k: string): string { return "B"; } has(k: string): boolean { return false; } push(x: number): string { return "B"; }
              test(k: string): string { return "B"; } next(): string { return "B"; } valueOf(): number { return 1; }
              go(): string { return this.get("k") + this.has("k") + this.push(1) + this.test("") + this.next() + this.valueOf(); } }
            class E extends B { get(k: string): string { return "E"; } has(k: string): boolean { return true; } push(x: number): string { return "E"; }
              test(k: string): string { return "E"; } next(): string { return "E"; } valueOf(): number { return 2; } }
            export function run(): string { const b: B = new E(); return b.go() + b.push(2); }
            """, "EtrueEEE2E" },
        { "statics_and_private_names_are_not_virtual", """
            class B { #p(): string { return "p"; } m(): string { return "B" + this.#p(); } static s(): string { return "s"; } }
            class E extends B { p(): string { return "q"; } static m(): string { return "S"; } }
            export function run(): string { const b: B = new E(); return b.m() + B.s() + E.m() + new E().p(); }
            """, "BpsSq" },
        { "error_families", """
            class AppError extends Error { code(): string { return "A"; } describe(): string { return this.code(); } toString(): string { return "At"; } }
            class NotFound extends AppError { code(): string { return "N"; } toString(): string { return "Nt"; } }
            class RangeError { m(): string { return "u"; } go(): string { return this.m(); } }
            class R extends RangeError { m(): string { return "r"; } }
            export function run(): string { const e: AppError = new NotFound("x"); return e.code() + e.describe() + e.toString() + (e instanceof Error) + new R().go(); }
            """, "NNNttruer" },
        { "tags", """
            class B { r: string = ""; t(s: TemplateStringsArray): string { return "B" + s[0]; } go(): string { return this.t`g`; }
              constructor() { this.r = this.t`c`; } }
            class E extends B { t(s: TemplateStringsArray): string { return "E" + s[0]; } }
            export function run(): string { const b: B = new E(); return b.t`x` + b.go() + b.r + new E().go() + new B().go(); }
            """, "ExEgEcEgBg" },
        { "inherited_tags", """
            class B { t(s: TemplateStringsArray, n: number): string { return "B" + n; } }
            class E extends B {}
            class F extends E { t(s: TemplateStringsArray, n: number): string { return "F" + n; } }
            export function run(): string { const e: E = new F(); const x = new F(); return e.t`a${1}` + x.t`b${2}` + new E().t`c${3}`; }
            """, "F1F2B3" },
        { "deep_recursion", """
            class B { m(n: number): number { return n <= 0 ? 0 : this.m(n - 1); } }
            class E extends B { m(n: number): number { return n <= 0 ? 1 : this.m(n - 1); } }
            export function run(): string { const b: B = new E(); let r = "" + b.m(500); try { b.m(400000); } catch (e: any) { r += e instanceof RangeError; } return r; }
            """, "1true" },
        { "abstract_methods", """
            abstract class S { abstract area(): number; twice(): number { return this.area() * 2; } }
            class Sq extends S { area(): number { return 4; } }
            class Ci extends S { area(): number { return 3; } }
            export function run(): string { const xs: S[] = [new Sq(), new Ci()]; return "" + xs[0].area() + xs[1].area() + xs[0].twice() + xs[1].twice(); }
            """, "4386" },
        { "abstract_through_the_chain", """
            abstract class S { abstract m(): string; go(): string { return this.m(); } all(): string { return [1, 2].map(i => this.m() + i).join(""); } }
            abstract class M extends S {}
            class A extends M { m(): string { return "A"; } }
            class B extends A { m(): string { return "B"; } }
            export function run(): string { const s: M = new B(); const a: A = new A(); return s.m() + s.go() + a.m() + new B().all() + (s.m)() + s!.m!() + s?.m(); }
            """, "BBAB1B2BBB" },
        { "abstract_calls_evaluate_in_order", """
            abstract class S { abstract m(x: string): string; abstract hit(): void; static use(s: S): string { return s.m("u"); } n: number = 0; }
            class A extends S { m(x: string): string { return x; } hit(): void { this.n++; } }
            let log = "";
            function r(): S { log += "r"; return new A(); }
            function a(): string { log += "a"; return "v"; }
            export function run(): string { const s: S = new A(); s.hit(); s.hit(); return r().m(a()) + log + S.use(s) + s.n; }
            """, "vrau2" },
        { "abstract_recursion_and_throw", """
            abstract class S { abstract m(n: number): number; abstract bad(): string; }
            class A extends S { m(n: number): number { const s: S = this; return n <= 0 ? 0 : s.m(n - 1); } bad(): string { throw new Error("boom"); } }
            export function run(): string { const s: S = new A(); let r = "" + s.m(500); try { s.m(400000); } catch (e: any) { r += e instanceof RangeError; } try { s.bad(); } catch (e: any) { r += e.message; } return r; }
            """, "0trueboom" },
        { "abstract_below_error", """
            abstract class AppError extends Error { abstract code(): string; show(): string { return this.code() + this.message; } }
            class NotFound extends AppError { code(): string { return "N"; } }
            export function run(): string { const e: AppError = new NotFound("x"); return e.code() + e.show(); }
            """, "NNx" },
        { "abstract_held_by_the_receiver", """
            abstract class S { abstract m(): string; }
            class A extends S { m(): string { return "A"; } }
            function f(s: S): string { return s.m(); }
            export function run(): string { const o: any = { m: () => "L" }; const a: S = new A(); const x: any = new A(); x.m = () => "F"; return f(o) + f(a) + f(x); }
            """, "LAF" },
        { "abstract_on_a_nullish_receiver", """
            abstract class S { abstract m(): string; }
            export function run(): string { const n: any = null; const s: S = n; try { return s.m(); } catch (e: any) { return "" + (e instanceof TypeError); } }
            """, "true" },
        { "abstract_in_a_class_expression", """
            abstract class S { abstract m(): string; n(): string { return this.m(); } }
            export function run(): string { const K = class extends S { m(): string { return "K"; } }; return new K().n() + new K().m(); }
            """, "KK" },
        { "optional_declarations", """
            class Q { o?(): string; call(): string { return this.o!(); } }
            class R extends Q { o(): string { return "R"; } }
            export function run(): string { const q: Q = new R(); let r = q.o!() + q.call(); try { new Q().o!(); } catch (e: any) { r += e instanceof TypeError; } return r; }
            """, "RRtrue" },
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
        if (name == "async_override")
            return;
        await using var runtime = await BuildAsync(("app.ts", source));
        Assert.Equal(expected, Run(RoundTrip(runtime.ActiveGeneration!.Modules["app"].Bytecode)));
    }

    [Fact]
    public async Task AcrossModules()
    {
        Assert.Equal("AaAaEt", await RunAsync(
            ("base.ts", """
                export abstract class S { abstract m(): string; k(): string { return "S"; } go(): string { return this.m() + this.k(); }
                  t(s: TemplateStringsArray): string { return "St"; } }
                """),
            ("impl.ts", """
                import { S } from "./base";
                export class A extends S { m(): string { return "A"; } k(): string { return "a"; } t(s: TemplateStringsArray): string { return "Et"; } }
                """),
            ("app.ts", """
                import { S } from "./base";
                import { A } from "./impl";
                export function run(): string { const s: S = new A(); return s.m() + s.k() + s.go() + s.t`x`; }
                """)));
    }

    // Where the class tables cannot show that the receiver's class descends from the declaring one,
    // and for objects that are not instances, a typed call runs the declared method.
    public static TheoryData<string, string, string> Limits => new()
    {
        { "repeated_name", """
            class B { m(): string { return "B"; } }
            function f(): string { class E extends B { m(): string { return "f"; } } const b: B = new E(); return b.m(); }
            function g(): string { class E extends B { m(): string { return "g"; } } const b: B = new E(); return b.m(); }
            export function run(): string { return f() + g(); }
            """, "BB" },
        { "anonymous_class_expression", """
            class B { m(): string { return "B"; } n(): string { return this.m(); } }
            export function run(): string { const K = class extends B { m(): string { return "K"; } }; return new K().n(); }
            """, "B" },
        { "objects_that_are_not_subclasses", Pair + """

            class Z { m(): string { return "Z"; } }
            function f(b: B): string { return b.m(); }
            export function run(): string { const o: any = { m: () => "L" }; const z: any = new Z(); return f(o) + f(z); }
            """, "BB" },
        { "own_field_over_an_override", Pair + """

            export function run(): string { const a: B = new E(); const x: any = a; x.m = () => "F"; return a.m(); }
            """, "E" },
        { "methods_as_values_spread_and_optional_calls", """
            class B { m(x: number): string { return "B" + x; } n(): string { return "B"; } }
            class E extends B { m(x: number): string { return "E" + x; } n(): string { return "E"; } }
            export function run(): string { const b: B = new E(); const f = b.n; const xs: number[] = [1]; return f() + b.m(...xs) + b.n?.(); }
            """, "BB1B" },
    };

    [Theory]
    [MemberData(nameof(Limits))]
    public async Task KeepTheDeclaredMethod(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    // A call of a method without a body never runs the method of another class.
    [Theory]
    [InlineData("""
        abstract class S { abstract m(): string; }
        function f(): string { class E extends S { m(): string { return "f"; } } const s: S = new E(); return s.m(); }
        function g(): string { class E extends S { m(): string { return "g"; } } const s: S = new E(); return s.m(); }
        export function run(): string { return f() + g(); }
        """, "m is not a function")]
    [InlineData("""
        abstract class S { abstract m(): string; }
        class A extends S { m(): string { return "A"; } }
        class Z {}
        export function run(): string { const a: S = new A(); const z: any = new Z(); let r = a.m(); const s: S = z; return r + s.m(); }
        """, "m is not a function")]
    [InlineData("""
        class Q { o?(): string; }
        export function run(): string { return "" + new Q().o?.(); }
        """, "Function 'Q::o' not found")]
    public async Task ACallWithoutAFunctionThrows(string source, string error)
    {
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(("app.ts", source)));
        Assert.Contains(error, thrown.Message);
    }

    // An older runtime rejects the operand of a method without a body: it is no function name, and
    // only CALL may name it.
    [Theory]
    [InlineData(Opcodes.CallVirt)]
    [InlineData(Opcodes.LoadFunc)]
    public async Task OnlyCallMayNameAMethodWithoutABody(byte opcode)
    {
        await using var runtime = await BuildAsync(("app.ts", """
            abstract class S { abstract m(): string; go(): string { return this.m(); } }
            export function run(): string { return ""; }
            """));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        Assert.DoesNotContain("S::m", image.FunctionIndex.Keys);
        var function = image.Functions[image.FunctionIndex["S::go"]];
        Assert.Contains(function.StringConstants, MethodOperand.IsVirtual);
        int at = 0;
        while (function.Instructions[at] != Opcodes.Call)
        {
            Assert.NotEqual(Opcodes.CallVirt, function.Instructions[at]);
            at += OpcodeFormats.InstructionSize(function.Instructions[at]);
        }
        BytecodeVerifier.Verify(image);
        function.Instructions[at] = opcode;
        Assert.Throws<BytecodeVerificationException>(() => BytecodeVerifier.Verify(image));
    }

    // An image without class tables keeps its typed calls; a method without a body is still found on
    // the receiver's class.
    [Fact]
    public async Task AnImageWithoutClassTables()
    {
        await using var runtime = await BuildAsync(("app.ts", """
            abstract class S { abstract z(): string; m(): string { return "S"; } }
            class E extends S { z(): string { return "z"; } m(): string { return "E"; } }
            export function run(): string { const s: S = new E(); return s.m() + s.z(); }
            """));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        var stripped = new BytecodeModule(image.Name,
            image.Functions.Where(function => !ClassMethods.IsClassTable(function)).ToArray())
        { ClassLineage = image.ClassLineage };
        Assert.Equal("Ez", Run(RoundTrip(image)));
        Assert.Equal("Sz", Run(stripped));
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
        return vm.Execute(image, "run", context: context)?.ToString();
    }

    private const string Base = "export class B { m(): string { return \"B\"; } go(): string { return this.m(); } }";
    private const string Plain = "import { B } from \"./base\"; export class E extends B {} export function make(): B { return new E(); }";
    private const string Overriding =
        "import { B } from \"./base\"; export class E extends B { m(): string { return \"E\"; } } export function make(): B { return new E(); }";
    private const string NoSubclass = "import { B } from \"./base\"; export function make(): B { return new B(); }";
    private const string App =
        "import { B } from \"./base\"; import { make } from \"./impl\"; export function run(): string { const b: B = make(); return b.m() + b.go(); }";
    private const string Abstract = "export abstract class B { abstract m(): string; go(): string { return this.m(); } }";

    // The files before, the file the reload writes, and what run() answers before and after.
    public static TheoryData<string, string, string, string, string, string> Reloads => new()
    {
        { "a_subclass_gains_an_override", Base, Plain, "impl", Overriding, "BB>EE" },
        { "a_subclass_drops_its_override", Base, Overriding, "impl", Plain, "EE>BB" },
        { "an_overriding_subclass_appears", Base, NoSubclass, "impl", Overriding, "BB>EE" },
        { "the_method_loses_its_body", Base, Overriding, "base", Abstract, "EE>EE" },
        { "the_method_gains_a_body", Abstract, Overriding, "base", Base, "EE>EE" },
        { "the_base_changes_below_an_override", Base, Overriding, "base",
            "export class B { m(): string { return \"B2\"; } go(): string { return \"<\" + this.m() + \">\"; } }", "EE>E<E>" },
    };

    [Theory]
    [MemberData(nameof(Reloads))]
    public async Task Reloading(string name, string baseSource, string impl, string changed, string text, string expected)
    {
        _ = name;
        await using var session = await Session.StartAsync(baseSource, impl, App);
        var before = await session.RunAsync();
        await session.Reload(changed, text);
        Assert.Equal(expected, before + ">" + await session.RunAsync());
    }

    // The override is seen with the module of the base, or the caller, still pending.
    [Theory]
    [InlineData("base", Base + " // edited")]
    [InlineData("app", App + " // edited")]
    public async Task ReloadingASubclassWhileAnotherModuleIsPending(string pending, string text)
    {
        await using var session = await Session.StartAsync(Base, Plain, App);
        session.Write(pending, text);
        await session.Reload("impl", Overriding);
        Assert.Equal("EE", await session.RunAsync());
    }

    // A pending override does not run before its module is reloaded.
    [Fact]
    public async Task APendingOverrideWaitsForItsReload()
    {
        await using var session = await Session.StartAsync(Base, Plain, App);
        session.Write("impl", Overriding);
        await session.Reload("app", App + " // edited");
        Assert.Equal("BB", await session.RunAsync());
        await session.Reload("impl", Overriding);
        Assert.Equal("EE", await session.RunAsync());
    }

    // A pending caller of a method that loses its body fails until it is reloaded.
    [Fact]
    public async Task APendingCallOfAMethodThatLosesItsBodyThrows()
    {
        await using var session = await Session.StartAsync(Base, Overriding, App);
        session.Write("app", App + " // edited");
        await session.Reload("base", Abstract);
        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => session.RunAsync());
        Assert.Contains("Function 'B::m' not found", thrown.Message);
        await session.Reload("app", App + " // reloaded");
        Assert.Equal("EE", await session.RunAsync());
    }

    private sealed class Session(DirectoryInfo directory, TypeSharpRuntime runtime) : IAsyncDisposable
    {
        private readonly List<string> _errors = new();

        internal static async Task<Session> StartAsync(string baseSource, string impl, string app)
        {
            var directory = Directory.CreateTempSubdirectory("ts-rt97-");
            foreach (var (name, source) in new[] { ("base", baseSource), ("impl", impl), ("app", app) })
                File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);
            var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var session = new Session(directory, runtime);
            runtime.ReloadError += (_, e) => session._errors.Add(e.ModuleName);
            return session;
        }

        internal void Write(string name, string source) =>
            File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);

        internal Task<string> RunAsync() => runtime.InvokeAsync<string>("app", "run");

        internal async Task Reload(string name, string source)
        {
            _errors.Clear();
            Write(name, source);
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, name + ".ts")),
                string.Join(",", _errors));
            Assert.Empty(_errors);
        }

        public async ValueTask DisposeAsync()
        {
            await runtime.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }
}
